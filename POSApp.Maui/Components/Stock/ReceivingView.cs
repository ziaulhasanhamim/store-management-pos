using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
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

namespace POSApp.Maui.Components;

public sealed class ReceivingViewState
{
    public string Mode { get; set; } = "receive"; // "receive" | "receipts"
    public string EntryType { get; set; } = "purchase"; // "purchase" | "return"
    public ReceivingOptions? Options { get; set; }
    public IReadOnlyList<Lookup> Categories { get; set; } = [];
    public IReadOnlyList<ProductCategoryRow> CategoryRows { get; set; } = [];

    public int? SupplierId { get; set; }
    public bool ShowNewSupplier { get; set; }
    public string NewSupName { get; set; } = string.Empty;
    public string NewSupPhone { get; set; } = string.Empty;
    public string NewSupDueText { get; set; } = string.Empty;
    public bool CreatingSupplier { get; set; }

    // Inline + New Product
    public bool ShowNewProduct { get; set; }
    public string NewProdName { get; set; } = string.Empty;
    public string NewProdBarcode { get; set; } = string.Empty;
    public string NewProdUnit { get; set; } = "piece";
    public string NewProdPrice { get; set; } = string.Empty;
    public string NewProdCost { get; set; } = string.Empty;
    public string NewProdReorder { get; set; } = string.Empty;
    public bool NewProdFraction { get; set; }
    public string NewProdDescription { get; set; } = string.Empty;
    public int? NewProdCategoryId { get; set; }
    public bool CreatingProduct { get; set; }

    public int? LocationId { get; set; }
    public string Invoice { get; set; } = string.Empty;
    public bool AllowDuplicateInvoice { get; set; }
    public string Notes { get; set; } = string.Empty;
    public List<ReceivingView.PurchaseLine> Lines { get; set; } = [];

    public string ExtraCostText { get; set; } = string.Empty;
    public LandedCostStrategy LandedStrategy { get; set; } = LandedCostStrategy.ByValue;
    public bool LandedExpanded { get; set; }

    // Split payments
    public List<ReceivingView.ReceivingPaymentRow> PaymentRows { get; set; } = [];

    public IReadOnlyList<ItemRow> SearchResults { get; set; } = [];
    public bool Searching { get; set; }
    public string SearchQuery { get; set; } = string.Empty;
    public bool SearchFocused { get; set; }
    public bool DraftRestored { get; set; }
    public string? PrefillBanner { get; set; }
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public bool Submitting { get; set; }
    public bool ShowCameraScanner { get; set; }
    public ReceivingView.PostedLabelBatch? LastPostedLabels { get; set; }
    public string? Error { get; set; }

    public IReadOnlyList<ReceiptRow> RecentReceipts { get; set; } = [];
    public string ReceiptSearch { get; set; } = string.Empty;
    public bool LoadingReceipts { get; set; }
    public int? SelectedReceiptId { get; set; }

    // Admin backdating & responsive width
    public bool BackdateEnabled { get; set; }
    public DateTime? BackdateTime { get; set; }
    public double ContainerWidth { get; set; }

    // Inline + New Location
    public bool ShowNewLocation { get; set; }
    public string NewLocName { get; set; } = string.Empty;
    public bool CreatingLocation { get; set; }
}

public sealed partial class ReceivingView : Component<ReceivingViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReceivingClient _receivingClient;
    [Inject] ICatalogClient _catalogClient;
    [Inject] AppNavigationState _navState;
    [Inject] LocalDraftStore _draftStore;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] SoundFeedbackService _sound;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private const string DraftKey = "receiving-draft";

    public sealed record PurchaseLine(Guid Key, ItemRow Product, string QuantityText, string CostText, bool IsReturn = false, string NewSellingPriceText = "");

    public sealed record PostedLabelBatch(string Number, IReadOnlyList<(int ProductId, decimal Qty, decimal? Price)> Lines);

    public sealed record ReceivingPaymentRow(Guid Key, PaymentMethod Method, string AmountText);

    private LayoutTier _tier = LayoutTier.Desktop;

    private string _query = string.Empty;
    private readonly Ref<CancellationTokenSource?> _searchCts = new(null);
    private readonly Ref<CancellationTokenSource?> _receiptsCts = new(null);
    private readonly Ref<CancellationTokenSource?> _blurCts = new(null);
    private bool _mounted;

    // Memoized landed cost totals
    private List<PurchaseLine>? _memoLines;
    private decimal _memoExtraCost = -1m;
    private LandedCostStrategy _memoStrategy;
    private (LandedCostAllocationResult Allocation, Dictionary<Guid, LandedCostLineAllocation> AllocMap, decimal BaseTotal, decimal GrandTotal) _memoResult;

    public ReceivingView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool CanViewCost => _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
    private bool IsReturnMode => State.EntryType == "return";

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    private (LandedCostAllocationResult Allocation, Dictionary<Guid, LandedCostLineAllocation> AllocMap, decimal BaseTotal, decimal GrandTotal) GetTotals()
    {
        var extraCost = ParseDecimal(State.ExtraCostText);
        if (ReferenceEquals(_memoLines, State.Lines) && _memoExtraCost == extraCost && _memoStrategy == State.LandedStrategy)
        {
            return _memoResult;
        }

        var purchaseInputs = State.Lines
            .Where(l => !l.IsReturn)
            .Select(l => new LandedCostLineInput(l.Key, ParseDecimal(l.QuantityText), ParseDecimal(l.CostText)))
            .ToList();
        var alloc = LandedCostAllocator.Allocate(purchaseInputs, extraCost, State.LandedStrategy);
        var map = alloc.Lines.ToDictionary(a => a.Key);

        decimal bTotal = 0m;
        decimal gTotal = 0m;
        foreach (var l in State.Lines)
        {
            var qty = ParseDecimal(l.QuantityText);
            var cost = ParseDecimal(l.CostText);
            var lineVal = decimal.Round(qty * cost, 2, MidpointRounding.AwayFromZero);
            if (l.IsReturn)
            {
                bTotal -= lineVal;
                gTotal -= lineVal;
            }
            else
            {
                bTotal += lineVal;
                gTotal += map.TryGetValue(l.Key, out var a) ? a.AdjustedLineTotal : lineVal;
            }
        }

        _memoLines = State.Lines;
        _memoExtraCost = extraCost;
        _memoStrategy = State.LandedStrategy;
        _memoResult = (alloc, map, bTotal, gTotal);
        return _memoResult;
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;
        _ = LoadOptionsAsync();
        _ = DebouncedSearchAsync(string.Empty, immediate: true, receivableOverride: true);

        var prefill = _navState.ConsumeReceivingPrefill();
        if (prefill is not null)
        {
            ApplyEditorState(prefill, $"Prefilled {prefill.Lines.Length} suggested line(s) from Order Intelligence.", false);
        }
        else
        {
            var saved = _draftStore.Load<ReceivingEditorState>(DraftKey);
            if (saved is not null && (saved.Lines.Length > 0 || !string.IsNullOrWhiteSpace(saved.Invoice) || !string.IsNullOrWhiteSpace(saved.Notes)))
            {
                ApplyEditorState(saved, null, true);
            }
        }
    }

    protected override void OnPropsChanged()
    {
        base.OnPropsChanged();
        if (_navState.ConsumeReceivingPrefill() is { } incoming)
        {
            ApplyEditorState(incoming, $"Prefilled {incoming.Lines.Length} suggested line(s) from Order Intelligence.", false);
        }
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_searchCts);
        RequestCancellation.CancelSlot(_receiptsCts);
        RequestCancellation.CancelSlot(_blurCts);
        base.OnWillUnmount();
    }

    private void HandleSearchFocus()
    {
        RequestCancellation.CancelSlot(_blurCts);
        if (!State.SearchFocused)
        {
            SetState(s => s.SearchFocused = true);
        }
    }

    private async Task HandleSearchUnfocusAsync()
    {
        var cts = RequestCancellation.Replace(_blurCts, out var token);
        var completed = await RequestCancellation.DelayAsync(180, token);
        RequestCancellation.ReleaseOwned(_blurCts, cts);
        if (_mounted && completed && !token.IsCancellationRequested)
        {
            SetState(s => s.SearchFocused = false);
        }
    }

    private async Task LoadRecentReceiptsAsync()
    {
        var cts = RequestCancellation.Replace(_receiptsCts, out var ct);
        SetState(s =>
        {
            s.LoadingReceipts = true;
            s.Error = null;
        });
        var res = await _receivingClient.ReceiptsAsync(ct).ToResultAsync(ct);
        RequestCancellation.ReleaseOwned(_receiptsCts, cts);
        if (!_mounted || ct.IsCancellationRequested) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled())
            {
                SetState(s =>
                {
                    s.LoadingReceipts = false;
                    s.Error = $"Unable to load recent receipts. {res.UserMessage()}";
                });
            }
            return;
        }
        SetState(s =>
        {
            s.LoadingReceipts = false;
            if (res.TryGetOk(out var receipts) && receipts is not null)
            {
                s.RecentReceipts = receipts;
            }
        });
    }

    private async Task LoadOptionsAsync()
    {
        var optsTask = _receivingClient.OptionsAsync().ToResultAsync();
        var catsTask = _catalogClient.GetCategoriesAsync(CancellationToken.None).ToResultAsync();
        var catRowsTask = _catalogClient.GetCategoryRowsAsync(CancellationToken.None).ToResultAsync();
        await Task.WhenAll(optsTask, catsTask, catRowsTask);
        if (!_mounted) return;

        var optsRes = await optsTask;
        if (optsRes.IsFailure)
        {
            if (!optsRes.IsCanceled()) SetState(s => s.Error = $"Unable to load receiving options. {optsRes.UserMessage()}");
            return;
        }
        var catsRes = await catsTask;
        if (catsRes.IsFailure)
        {
            if (!catsRes.IsCanceled()) SetState(s => s.Error = $"Unable to load receiving options. {catsRes.UserMessage()}");
            return;
        }
        var catRowsRes = await catRowsTask;

        if (!optsRes.TryGetOk(out var opts) || opts is null) return;
        if (!catsRes.TryGetOk(out var cats) || cats is null) return;

        SetState(s =>
        {
            s.Options = opts;
            s.Categories = cats;
            s.CategoryRows = catRowsRes.TryGetOk(out var rows) && rows is not null
                ? rows
                : cats.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList();
            if (!s.LocationId.HasValue && opts.Locations.Count > 0)
            {
                s.LocationId = opts.Locations[0].Id;
            }
            if (!s.SupplierId.HasValue && opts.Suppliers.Count > 0)
            {
                s.SupplierId = opts.Suppliers[0].Id;
            }
            if (!s.NewProdCategoryId.HasValue && cats.Count > 0)
            {
                s.NewProdCategoryId = cats[0].Id;
            }
        });
    }

    private async Task SearchProductsAsync(string q, CancellationToken ct, bool receivableOnly)
    {
        SetState(s => s.Searching = true);
        var res = await _receivingClient.SearchAsync(q.Trim(), ct, locationId: null, receivableOnly: receivableOnly).ToResultAsync(ct);
        if (!_mounted || ct.IsCancellationRequested) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled())
            {
                SetState(s =>
                {
                    s.Searching = false;
                    s.Error = res.UserMessage();
                });
            }
            return;
        }
        SetState(s =>
        {
            s.Searching = false;
            if (res.TryGetOk(out var results) && results is not null)
            {
                s.SearchResults = results;
            }
        });
    }

    private async Task DebouncedSearchAsync(string q, bool immediate = false, bool? receivableOverride = null)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        _ = await ResultTaskExtensions.TryAsync(async () =>
        {
            if (!immediate && !await RequestCancellation.DelayAsync(220, ct)) return;
            await SearchProductsAsync(q, ct, receivableOverride ?? !IsReturnMode);
        }, ct);
        RequestCancellation.ReleaseOwned(_searchCts, cts);
    }

    private void ApplyEditorState(ReceivingEditorState state, string? bannerText, bool isRestoredDraft)
    {
        SetState(s =>
        {
            s.RequestId = state.RequestId != Guid.Empty ? state.RequestId : Guid.NewGuid();
            if (state.SupplierId > 0) s.SupplierId = state.SupplierId;
            if (state.LocationId > 0) s.LocationId = state.LocationId;
            s.Invoice = state.Invoice ?? string.Empty;
            s.AllowDuplicateInvoice = state.AllowDuplicateInvoice;
            s.Notes = state.Notes ?? string.Empty;
            s.Lines = state.Lines.Select(l => new PurchaseLine(
                Guid.NewGuid(),
                l.Product,
                Math.Abs(l.Quantity).ToString("0.##", CultureInfo.InvariantCulture),
                l.Cost.ToString("0.##", CultureInfo.InvariantCulture),
                IsReturn: l.Quantity < 0m)).ToList();
            if (state.Payments.Length > 0)
            {
                s.PaymentRows = state.Payments.Select(p => new ReceivingPaymentRow(
                    Guid.NewGuid(),
                    p.Method,
                    p.Amount > 0m ? p.Amount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty)).ToList();
            }
            s.DraftRestored = isRestoredDraft;
            s.PrefillBanner = bannerText;
        });
    }

    private void PersistDraft(
        int? supId,
        int? locId,
        string inv,
        bool allowDup,
        string nts,
        List<PurchaseLine> curLines,
        List<ReceivingPaymentRow> curPayments)
    {
        if (curLines.Count == 0 && string.IsNullOrWhiteSpace(inv) && string.IsNullOrWhiteSpace(nts))
        {
            _draftStore.Delete(DraftKey);
            return;
        }
        var payments = curPayments
            .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
            .Where(p => p.Amount > 0m)
            .ToArray();

        var state = new ReceivingEditorState(
            RequestId: State.RequestId,
            SupplierId: supId ?? 0,
            LocationId: locId ?? 0,
            WorkingDate: State.Options?.WorkingDate,
            Invoice: string.IsNullOrWhiteSpace(inv) ? null : inv,
            AllowDuplicateInvoice: allowDup,
            Notes: string.IsNullOrWhiteSpace(nts) ? null : nts,
            Payments: payments,
            Lines: curLines.Select(l =>
            {
                var absQ = ParseDecimal(l.QuantityText);
                var signedQ = l.IsReturn ? -absQ : absQ;
                var c = ParseDecimal(l.CostText);
                return new ReceivingEditorLine(l.Product, signedQ, c, absQ > 0m, c >= 0m);
            }).ToArray());
        _draftStore.ScheduleSave(DraftKey, state);
    }

    private void ClearDraftAndReset()
    {
        _draftStore.Delete(DraftKey);
        SetState(s =>
        {
            s.DraftRestored = false;
            s.PrefillBanner = null;
            s.RequestId = Guid.NewGuid();
            s.Invoice = string.Empty;
            s.AllowDuplicateInvoice = false;
            s.Notes = string.Empty;
            s.Lines = [];
            s.ExtraCostText = string.Empty;
            s.PaymentRows = [];
            s.BackdateEnabled = false;
            s.BackdateTime = null;
            s.Error = null;
        });
    }

    private void AddLine(ItemRow item)
    {
        var isRet = IsReturnMode;
        var next = new List<PurchaseLine>(State.Lines);
        var idx = next.FindIndex(l => l.Product.Id == item.Id && l.IsReturn == isRet);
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
                initialCost.ToString("0.##", CultureInfo.InvariantCulture),
                IsReturn: isRet));
        }
        SetState(s =>
        {
            s.Error = null;
            s.Lines = next;
        });
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, next, State.PaymentRows);
        _essentials.HapticClick();
    }

    private void UpdateLine(Guid key, string? qtyText = null, string? costText = null, bool? isReturn = null, string? newSellingPriceText = null)
    {
        var next = State.Lines.Select(l => l.Key == key
            ? l with
            {
                QuantityText = qtyText ?? l.QuantityText,
                CostText = costText ?? l.CostText,
                IsReturn = isReturn ?? l.IsReturn,
                NewSellingPriceText = newSellingPriceText ?? l.NewSellingPriceText
            }
            : l).ToList();
        SetState(s => s.Lines = next);
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, next, State.PaymentRows);
    }

    private void StepLineQty(Guid key, decimal delta)
    {
        var next = new List<PurchaseLine>(State.Lines);
        var idx = next.FindIndex(l => l.Key == key);
        if (idx < 0) return;
        var updated = ParseDecimal(next[idx].QuantityText) + delta;
        if (updated <= 0m) next.RemoveAt(idx);
        else next[idx] = next[idx] with { QuantityText = updated.ToString("0.##", CultureInfo.InvariantCulture) };
        SetState(s => s.Lines = next);
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, next, State.PaymentRows);
    }

    private void RemoveLine(Guid key)
    {
        var next = State.Lines.Where(l => l.Key != key).ToList();
        SetState(s => s.Lines = next);
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, next, State.PaymentRows);
    }

    private async Task CreateSupplierAsync()
    {
        var name = State.NewSupName.Trim();
        if (string.IsNullOrWhiteSpace(name) || State.CreatingSupplier)
        {
            SetState(s => s.Error = "Enter a supplier name.");
            return;
        }
        SetState(s =>
        {
            s.CreatingSupplier = true;
            s.Error = null;
        });
        var phone = string.IsNullOrWhiteSpace(State.NewSupPhone) ? null : State.NewSupPhone.Trim();
        var opening = decimal.TryParse(State.NewSupDueText?.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedDue)
            ? parsedDue
            : 0m;
        var res = await _receivingClient.AddSupplierAsync(new SupplierInput(name, phone, opening)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.CreatingSupplier = false;
                if (!res.IsCanceled()) s.Error = $"Unable to add supplier. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateParties(_cache);
        await LoadOptionsAsync();
        if (!_mounted) return;
        _essentials.HapticClick();
        SetState(s =>
        {
            s.CreatingSupplier = false;
            if (res.TryGetOk(out var newSupId)) s.SupplierId = newSupId;
            s.ShowNewSupplier = false;
            s.NewSupName = string.Empty;
            s.NewSupPhone = string.Empty;
            s.NewSupDueText = string.Empty;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Supplier '{name}' added");
    }

    private async Task CreateLocationInlineAsync()
    {
        var name = State.NewLocName.Trim();
        if (string.IsNullOrWhiteSpace(name) || State.CreatingLocation)
        {
            SetState(s => s.Error = "Enter a location name.");
            return;
        }
        SetState(s =>
        {
            s.CreatingLocation = true;
            s.Error = null;
        });
        var res = await _receivingClient.AddLocationAsync(new LocationInput(name)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.CreatingLocation = false;
                if (!res.IsCanceled()) s.Error = $"Unable to add location. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        await LoadOptionsAsync();
        if (!_mounted) return;
        _essentials.HapticClick();
        SetState(s =>
        {
            s.CreatingLocation = false;
            if (res.TryGetOk(out var newLocId)) s.LocationId = newLocId;
            s.ShowNewLocation = false;
            s.NewLocName = string.Empty;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Location '{name}' added");
    }

    private async Task CreateProductInlineAsync()
    {
        if (State.CreatingProduct) return;
        var name = State.NewProdName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a product name.");
            return;
        }
        var catId = State.NewProdCategoryId ?? State.Categories.FirstOrDefault()?.Id ?? 0;
        var supId = State.SupplierId ?? State.Options?.Suppliers.FirstOrDefault()?.Id ?? 0;
        if (catId <= 0 || supId <= 0)
        {
            SetState(s => s.Error = "Choose a category and supplier for the new product.");
            return;
        }
        SetState(s =>
        {
            s.CreatingProduct = true;
            s.Error = null;
        });
        var barcode = string.IsNullOrWhiteSpace(State.NewProdBarcode) ? null : State.NewProdBarcode.Trim();
        var reorder = int.TryParse(State.NewProdReorder?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rl) && rl >= 0 ? rl : 0;
        var res = await _receivingClient.SaveProductAsync(new ProductInput
        {
            Name = name,
            Barcode = barcode,
            GenerateBarcodeWhenEmpty = barcode is null,
            Unit = string.IsNullOrWhiteSpace(State.NewProdUnit) ? "piece" : State.NewProdUnit.Trim(),
            SellingPrice = ParseDecimal(State.NewProdPrice),
            CostPrice = ParseDecimal(State.NewProdCost),
            ReorderLevel = reorder,
            AllowFractionUnit = State.NewProdFraction,
            Description = string.IsNullOrWhiteSpace(State.NewProdDescription) ? null : State.NewProdDescription.Trim(),
            CategoryId = catId,
            SupplierId = supId
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.CreatingProduct = false;
                if (!res.IsCanceled()) s.Error = $"Unable to create product. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticClick();
        SetState(s =>
        {
            s.CreatingProduct = false;
            s.ShowNewProduct = false;
            s.NewProdName = string.Empty;
            s.NewProdBarcode = string.Empty;
            s.NewProdUnit = "piece";
            s.NewProdPrice = string.Empty;
            s.NewProdCost = string.Empty;
            s.NewProdReorder = string.Empty;
            s.NewProdFraction = false;
            s.NewProdDescription = string.Empty;
        });
        if (res.TryGetOk(out var createdProd) && createdProd is not null)
        {
            AddLine(createdProd);
            if (_toaster is not null) await _toaster.SuccessAsync($"Added '{createdProd.Name}' to receipt");
        }
    }

    private void AddPaymentTender(PaymentMethod method, decimal netPayable, decimal totalPaid)
    {
        var remaining = Math.Max(0m, netPayable - totalPaid);
        var next = State.PaymentRows.ToList();
        next.Add(new ReceivingPaymentRow(
            Guid.NewGuid(),
            method,
            remaining > 0m ? remaining.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty));
        SetState(s => s.PaymentRows = next);
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, next);
    }

    private void SetSingleFullPayment(decimal netPayable, PaymentMethod method = PaymentMethod.Cash)
    {
        if (netPayable <= 0m)
        {
            SetState(s => s.PaymentRows = []);
            PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, []);
            return;
        }
        var m = State.PaymentRows.FirstOrDefault()?.Method ?? method;
        var next = new List<ReceivingPaymentRow>
        {
            new(Guid.NewGuid(), m, netPayable.ToString("0.##", CultureInfo.InvariantCulture))
        };
        SetState(s => s.PaymentRows = next);
        PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, next);
    }

    private async Task SubmitReceiveAsync()
    {
        if (State.Submitting) return;
        if (!State.SupplierId.HasValue || State.SupplierId.Value <= 0)
        {
            SetState(s => s.Error = "Select a supplier.");
            return;
        }
        if (!State.LocationId.HasValue || State.LocationId.Value <= 0)
        {
            SetState(s => s.Error = "Select a destination location.");
            return;
        }
        if (State.Lines.Count == 0 || State.Lines.Any(l => ParseDecimal(l.QuantityText) <= 0m))
        {
            SetState(s => s.Error = "Add at least one line with quantity greater than 0.");
            return;
        }

        var (_, allocMap, _, grandTotal) = GetTotals();
        var totalPaid = grandTotal < 0m ? 0m : State.PaymentRows.Sum(r => ParseDecimal(r.AmountText));
        var netPayable = Math.Max(0m, grandTotal);
        var addedToDue = grandTotal < 0m ? grandTotal : Math.Max(0m, netPayable - totalPaid);
        var selectedSupplier = State.Options?.Suppliers.FirstOrDefault(s => s.Id == State.SupplierId);

        if (grandTotal >= 0m && totalPaid > netPayable)
        {
            SetState(s => s.Error = "Total payment cannot exceed the purchase total.");
            return;
        }
        if (State.AllowDuplicateInvoice && !string.IsNullOrWhiteSpace(State.Invoice) && string.IsNullOrWhiteSpace(State.Notes))
        {
            SetState(s => s.Error = "Add a note explaining the additional delivery when Allow Duplicate Invoice is checked.");
            return;
        }

        var supName = selectedSupplier?.Name ?? "Supplier";
        var locName = State.Options?.Locations.FirstOrDefault(l => l.Id == State.LocationId.Value)?.Name ?? "Location";
        var labelVerb = grandTotal < 0m ? "Supplier Return" : "Purchase Receiving";

        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                $"Confirm {labelVerb}",
                $"{State.Lines.Count} line(s) for {supName} at {locName}\nTotal: {UiHelpers.Money(grandTotal, Currency)}\nPaid: {UiHelpers.Money(totalPaid, Currency)}\nDue Change: {UiHelpers.Money(addedToDue, Currency)}",
                grandTotal < 0m ? "Post Return" : "Post Receiving",
                "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.Submitting = true;
            s.Error = null;
        });

        var currentLines = State.Lines;
        var receiveLines = currentLines.Select(l =>
        {
            var absQty = ParseDecimal(l.QuantityText);
            var signedQty = l.IsReturn ? -absQty : absQty;
            var unitCost = !l.IsReturn && allocMap.TryGetValue(l.Key, out var alloc)
                ? alloc.AdjustedUnitCost
                : ParseDecimal(l.CostText);
            return new ReceiveLine(l.Product.Id, signedQty, unitCost);
        }).ToList();

        var paymentsPayload = grandTotal < 0m
            ? Array.Empty<PaymentInput>()
            : State.PaymentRows
                .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
                .Where(p => p.Amount > 0m)
                .ToArray();
        var primaryMethod = paymentsPayload.FirstOrDefault()?.Method ?? PaymentMethod.Cash;

        DateTimeOffset? transactionTime = null;
        if (State.Options?.CanBackdate == true && State.BackdateEnabled && State.BackdateTime is { } bt)
        {
            transactionTime = new DateTimeOffset(bt, TimeZoneInfo.Local.GetUtcOffset(bt));
        }

        var cmd = new ReceiveCommand(
            RequestId: State.RequestId,
            SupplierId: State.SupplierId.Value,
            LocationId: State.LocationId.Value,
            Lines: receiveLines,
            Payment: paymentsPayload.Sum(p => p.Amount),
            Method: primaryMethod,
            Invoice: string.IsNullOrWhiteSpace(State.Invoice) ? null : State.Invoice.Trim(),
            Notes: string.IsNullOrWhiteSpace(State.Notes) ? null : State.Notes.Trim())
        {
            AllowDuplicateInvoice = State.AllowDuplicateInvoice,
            Payments = paymentsPayload,
            TransactionTime = transactionTime
        };

        var res = await _receivingClient.ReceiveAsync(cmd).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Submitting = false;
                if (!res.IsCanceled()) s.Error = $"Receiving failed. {res.UserMessage()}";
            });
            return;
        }

        // Update optional inline New Selling Price overrides via ICatalogClient.UpdateProductAsync
        var priceOverrides = currentLines
            .Where(l => !l.IsReturn && !string.IsNullOrWhiteSpace(l.NewSellingPriceText))
            .Select(l => (Line: l, Price: ParseDecimal(l.NewSellingPriceText)))
            .Where(x => x.Price > 0m)
            .ToArray();
        if (priceOverrides.Length > 0)
        {
            var catsRes = await _catalogClient.GetCategoriesAsync().ToResultAsync();
            var cats = catsRes.TryGetOk(out var catList) ? catList : [];
            foreach (var (line, newSellPrice) in priceOverrides)
            {
                var catId = cats.FirstOrDefault(c => string.Equals(c.Name, line.Product.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? 0;
                if (catId <= 0 || line.Product.SupplierId <= 0) continue;
                var adjUnit = allocMap.TryGetValue(line.Key, out var alloc) ? alloc.AdjustedUnitCost : ParseDecimal(line.CostText);
                _ = await _catalogClient.UpdateProductAsync(line.Product.Id, new ProductInput
                {
                    Name = line.Product.Name,
                    Barcode = line.Product.Barcode,
                    Unit = line.Product.Unit,
                    SellingPrice = newSellPrice,
                    CostPrice = adjUnit > 0m ? adjUnit : (line.Product.Cost ?? 0m),
                    ReorderLevel = line.Product.ReorderLevel,
                    IsNonStocked = line.Product.IsNonStocked,
                    AllowFractionUnit = line.Product.AllowFractionUnit,
                    CategoryId = catId,
                    SupplierId = line.Product.SupplierId
                }).ToResultAsync();
            }
        }

        var positiveBatch = currentLines
            .Where(l => !l.IsReturn && ParseDecimal(l.QuantityText) > 0m)
            .Select(l =>
            {
                var p = ParseDecimal(l.NewSellingPriceText);
                return (l.Product.Id, ParseDecimal(l.QuantityText), (decimal?)(p > 0m ? p : l.Product.Price));
            })
            .ToArray();

        CacheInvalidator.InvalidatePurchase(_cache);
        _essentials.HapticLongPress();
        ClearDraftAndReset();
        await LoadOptionsAsync();
        if (!_mounted) return;
        SetState(s =>
        {
            s.Submitting = false;
            if (res.TryGetOk(out var postedOk) && postedOk is not null && positiveBatch.Length > 0)
            {
                s.LastPostedLabels = new PostedLabelBatch(postedOk.Number, positiveBatch);
            }
        });
        if (res.TryGetOk(out var posted) && posted is not null && _toaster is not null)
        {
            await _toaster.SuccessAsync($"Posted #{posted.Number} · {UiHelpers.Money(posted.Total, Currency)}");
        }
    }

    private async Task PrintPostedLabelsAsync(PostedLabelBatch batch)
    {
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var ids = batch.Lines.Select(x => x.ProductId).Distinct().ToArray();
            var labels = await _catalogClient.GetLabelsAsync(ids);
            var labelMap = labels.ToDictionary(l => l.Id);
            var items = batch.Lines
                .Where(x => labelMap.ContainsKey(x.ProductId))
                .Select(x => (
                    Label: labelMap[x.ProductId],
                    Price: x.Price,
                    Copies: Math.Clamp((int)Math.Ceiling(x.Qty), 1, 500)))
                .ToArray();
            if (items.Length == 0) return false;
            var pdf = InvoicePdfRenderer.RenderBarcodeLabelsPdf(items, 50, 30, _brand.StoreName, Currency);
            return await _printer.PrintPdfAsync(pdf, $"Labels_{batch.Number}.pdf", $"Barcode Labels · {batch.Number}");
        });
        if (!_mounted) return;
        if (res.IsFailure) SetState(s => s.Error = $"Unable to print labels. {res.UserMessage()}");
        else if (_toaster is not null)
        {
            await _toaster.InfoAsync(res.TryGetOk(out var ok) && ok ? "Opened barcode label print dialog" : "No labels found");
        }
    }

    private async Task HandleCameraBarcodeAsync(string code)
    {
        var findRes = await _catalogClient.FindByBarcodeAsync(code.Trim()).ToResultAsync();
        if (!_mounted) return;
        if (findRes.TryGetOk(out var item) && item is not null)
        {
            _sound.PlaySuccess();
            var existing = State.Lines.FirstOrDefault(l => l.Product.Id == item.Id && l.IsReturn == IsReturnMode);
            if (existing is not null)
            {
                StepLineQty(existing.Key, 1m);
            }
            else
            {
                var next = State.Lines.ToList();
                next.Add(new PurchaseLine(
                    Guid.NewGuid(),
                    item,
                    "1",
                    (item.Cost ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    IsReturnMode));
                SetState(s => s.Lines = next);
                PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, next, State.PaymentRows);
            }
            if (_toaster is not null) await _toaster.SuccessAsync($"Added {item.Name}");
        }
        else
        {
            _sound.PlayError();
            SetState(s => s.Error = $"No item matched barcode '{code}'.");
        }
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var canViewCost = CanViewCost;
        var isReturnMode = IsReturnMode;
        var pad = _tier == LayoutTier.Phone ? 12 : 18;
        var effectiveWidth = State.ContainerWidth;
        var stackLayout = _tier == LayoutTier.Phone || (effectiveWidth > 0 && effectiveWidth < 900);
        var sidebarWidth = effectiveWidth >= 900
            ? Math.Clamp(Math.Min(360, effectiveWidth * 0.36), 280, 360)
            : (_tier == LayoutTier.Tablet ? 300 : 360);

        var extraCost = ParseDecimal(State.ExtraCostText);
        var (allocation, allocMap, baseTotal, grandTotal) = GetTotals();
        var totalPaid = grandTotal < 0m ? 0m : State.PaymentRows.Sum(r => ParseDecimal(r.AmountText));
        var netPayable = Math.Max(0m, grandTotal);
        var addedToDue = grandTotal < 0m ? grandTotal : Math.Max(0m, netPayable - totalPaid);
        var selectedSupplier = State.Options?.Suppliers.FirstOrDefault(s => s.Id == State.SupplierId);
        var supplierBalanceAfter = (selectedSupplier?.Balance ?? 0m) + grandTotal - totalPaid;

        VisualNode RenderInlineNewProductCard() =>
            Border(
                VStack(6,
                    Grid("Auto", "*,Auto",
                        Label("Quick-Create & Add Product")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(12)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        Button("×", () => SetState(s => s.ShowNewProduct = false))
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .TextColor(BrandTheme.TextSecondary)
                            .WidthRequest(26)
                            .HeightRequest(26)
                            .CornerRadius(6)
                            .GridColumn(1)
                    ),
                    Grid("Auto", "1.4*,1*",
                        new ShinyTextEntry().Placeholder("Product name *").Text(State.NewProdName).OnTextChanged((_, e) => SetState(s => s.NewProdName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Barcode (auto if empty)").Text(State.NewProdBarcode).OnTextChanged((_, e) => SetState(s => s.NewProdBarcode = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                    ).ColumnSpacing(6),
                    Grid("Auto", canViewCost ? "*,*,*" : "*,*",
                        new ShinyTextEntry().Placeholder("Unit (piece)").Text(State.NewProdUnit).OnTextChanged((_, e) => SetState(s => s.NewProdUnit = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Selling Price").Text(State.NewProdPrice).OnTextChanged((_, e) => SetState(s => s.NewProdPrice = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                        canViewCost
                            ? new ShinyTextEntry().Placeholder("Cost Price").Text(State.NewProdCost).OnTextChanged((_, e) => SetState(s => s.NewProdCost = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                            : null
                    ).ColumnSpacing(6),
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry().Placeholder("Reorder Level (e.g. 5)").Text(State.NewProdReorder).OnTextChanged((_, e) => SetState(s => s.NewProdReorder = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        UiHelpers.Chip(State.NewProdFraction ? "Fractional ON" : "Allow Fractions", State.NewProdFraction, () => SetState(s => s.NewProdFraction = !s.NewProdFraction)).VCenter().GridColumn(1)
                    ).ColumnSpacing(6),
                    new ShinyTextEntry().Placeholder("Description (optional)").Text(State.NewProdDescription).OnTextChanged((_, e) => SetState(s => s.NewProdDescription = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                    new CategoryPicker()
                        .Items(State.CategoryRows.Count > 0 ? State.CategoryRows : State.Categories.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                        .SelectedId(State.NewProdCategoryId)
                        .Placeholder("Category *")
                        .OnSelectedId(id => SetState(s => s.NewProdCategoryId = id)),
                    new ShinyButton()
                        .Text(State.CreatingProduct ? "Creating…" : "Create & Add Line")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(State.CreatingProduct)
                        .IsEnabled(!string.IsNullOrWhiteSpace(State.NewProdName) && !State.CreatingProduct)
                        .HeightRequest(34)
                        .HFill()
                        .OnClicked(CreateProductInlineAsync)
                ).Padding(10)
            )
            .BackgroundColor(BrandTheme.CardElevated)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        VisualNode RenderMatchList()
        {
            var visible = State.SearchResults.Take(30).ToList();
            if (State.Searching && visible.Count == 0)
            {
                return Border(
                    Label("Searching products…")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(12)
                        .Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            if (visible.Count == 0)
            {
                return Border(
                    Grid("Auto", "*,Auto",
                        Label(string.IsNullOrWhiteSpace(State.SearchQuery) ? "Type to search receivable products" : "No matching products")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("+ New Item")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(28)
                            .FontSize(11)
                            .OnClicked(() => SetState(s => s.ShowNewProduct = true))
                            .GridColumn(1)
                    ).Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            return Border(
                ScrollView(
                    VStack(0,
                        visible.Select(item =>
                        {
                            var stockLabel = item.IsNonStocked ? "Service" : $"{item.Stock:0.##} {item.Unit} in stock";
                            var meta = string.IsNullOrWhiteSpace(item.Barcode)
                                ? $"#{item.Id} · {stockLabel}"
                                : $"#{item.Id} · {stockLabel} · {item.Barcode}";
                            var recAttrs = item.Attributes
                                .Where(a => a.ShowInReceiving && !string.IsNullOrWhiteSpace(a.Value))
                                .Take(3)
                                .ToList();

                            return Border(
                                Grid("Auto", "*,Auto",
                                    VStack(2,
                                        Label(item.Name)
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        Label(meta)
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(10)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        recAttrs.Count > 0
                                            ? Label(string.Join(" · ", recAttrs.Select(a => $"{a.DisplayName}: {a.Value}")))
                                                .TextColor(BrandTheme.SkySoftFg)
                                                .FontSize(10)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                            : null
                                    )
                                    .VCenter()
                                    .GridColumn(0),
                                    HStack(8,
                                        canViewCost
                                            ? Label(item.Cost.HasValue ? UiHelpers.Money(item.Cost.Value, currency) : "No cost")
                                                .TextColor(BrandTheme.TextSecondary)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                            : null,
                                        new PillView()
                                            .Text(isReturnMode ? "− Return" : "+ Add")
                                            .Type(isReturnMode ? PillType.Warning : PillType.Info)
                                            .FontSize(10)
                                            .VCenter()
                                    )
                                    .Margin(8, 0, 0, 0)
                                    .VCenter()
                                    .GridColumn(1)
                                )
                                .Padding(10, 7)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(0.5)
                            .OnTapped(() => AddLine(item))
                            .WithContextMenu(
                                new ContextMenuAction(isReturnMode ? "Add as Return Line" : "Add to Purchase", () => AddLine(item)),
                                new ContextMenuAction(
                                    string.IsNullOrWhiteSpace(item.Barcode) ? "Copy Name" : $"Copy Barcode ({item.Barcode})",
                                    () => _ = _essentials.CopyTextAsync(string.IsNullOrWhiteSpace(item.Barcode) ? item.Name : item.Barcode),
                                    IsSeparatorBefore: true),
                                new ContextMenuAction("Copy Product Name", () => _ = _essentials.CopyTextAsync(item.Name))
                            );
                        })
                    )
                )
                .MaximumHeightRequest(220)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
        }

        VisualNode RenderItemsFirstLeftContent() =>
            VStack(12,
                // Top action bar: Add-as-return toggle + New Item + Clear Draft (unified buy & return lines in one purchase)
                new ShinyFlexLayout([
                    UiHelpers.Chip(
                        isReturnMode ? "☑ Add as return (−)" : "☐ Add as return (−)",
                        isReturnMode,
                        () =>
                        {
                            var next = isReturnMode ? "purchase" : "return";
                            SetState(s => s.EntryType = next);
                            _ = DebouncedSearchAsync(_query, immediate: true, receivableOverride: next != "return");
                        }),

                    new ShinyButton()
                        .Text(State.ShowNewProduct ? "Close New Item" : "+ New Item")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(32)
                        .FontSize(11)
                        .OnClicked(() => SetState(s => s.ShowNewProduct = !s.ShowNewProduct)),

                    (State.DraftRestored || State.Lines.Count > 0)
                        ? new ShinyButton()
                            .Text("Clear Draft")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .FontSize(11)
                            .OnClicked(ClearDraftAndReset)
                        : null
                ])
                .Wrap(FlexWrap.Wrap)
                .AlignItems(FlexAlignItems.Center)
                .ColumnSpacing(8)
                .RowSpacing(6),

                // Prefill / Draft restored banner
                State.PrefillBanner is not null
                    ? Border(
                        Grid("Auto", "*,Auto",
                            HStack(8,
                                new PillView().Text("Order Intelligence").Type(PillType.Info).FontSize(10).VCenter(),
                                Label(State.PrefillBanner)
                                    .TextColor(BrandTheme.SkySoftFg)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .LineBreakMode(LineBreakMode.TailTruncation)
                                    .VCenter()
                            ).GridColumn(0),
                            Button("Clear", ClearDraftAndReset)
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(10)
                                .HeightRequest(26)
                                .CornerRadius(6)
                                .GridColumn(1)
                        ).Padding(10, 6)
                    )
                    .BackgroundColor(BrandTheme.SkySoft)
                    .Stroke(BrandTheme.SkySoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : State.DraftRestored
                        ? Border(
                            Grid("Auto", "Auto,*,Auto",
                                new PillView().Text("Draft Restored").Type(PillType.Warning).FontSize(10).VCenter().GridColumn(0),
                                Label("Unposted purchase draft recovered.")
                                    .TextColor(BrandTheme.WarningSoftFg)
                                    .FontSize(11)
                                    .Margin(8, 0)
                                    .VCenter()
                                    .GridColumn(1),
                                Button("Clear Draft", ClearDraftAndReset)
                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(10)
                                    .HeightRequest(26)
                                    .CornerRadius(6)
                                    .GridColumn(2)
                            ).Padding(10, 6)
                        )
                        .BackgroundColor(BrandTheme.WarningSoft)
                        .Stroke(BrandTheme.WarningSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,

                // Inline quick-create product card
                State.ShowNewProduct ? RenderInlineNewProductCard() : null,

                // Search & Select Item Card
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label("Items")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label($"{State.Lines.Count} line(s)")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry()
                                .Placeholder("Search name, barcode, or ID…")
                                .Text(State.SearchQuery)
                                .OnFocused(HandleSearchFocus)
                                .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                                .OnTextChanged((_, e) =>
                                {
                                    var q = e.NewTextValue ?? string.Empty;
                                    var changed = q != _query;
                                    _query = q;
                                    SetState(s =>
                                    {
                                        s.SearchQuery = q;
                                        if (changed && !string.IsNullOrEmpty(q))
                                        {
                                            RequestCancellation.CancelSlot(_blurCts);
                                            s.SearchFocused = true;
                                        }
                                    });
                                    _ = DebouncedSearchAsync(q);
                                })
                                .HeightRequest(40)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Scan")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(40)
                                .Margin(8, 0, 0, 0)
                                .OnClicked(() => SetState(s => s.ShowCameraScanner = true))
                                .GridColumn(1)
                        ),
                        State.SearchFocused ? RenderMatchList() : null
                    ),
                    padding: 12),

                // Purchase Lines editor directly below search (supports mixed buy & return lines)
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label($"Purchase Lines ({State.Lines.Count})")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label(grandTotal < 0m ? $"−{UiHelpers.Money(Math.Abs(grandTotal), currency)}" : UiHelpers.Money(grandTotal, currency))
                                .TextColor(grandTotal < 0m ? BrandTheme.WarningSoftFg : BrandTheme.PrimarySoftFg)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        State.Lines.Count == 0
                            ? UiHelpers.EmptyState(
                                "No items added yet",
                                "Search or scan an item above. Mix buy (+) and return (−) lines on the same receipt.")
                            : VStack(8,
                                State.Lines.Select(line =>
                                {
                                    var alloc = !line.IsReturn && allocMap.TryGetValue(line.Key, out var a) ? a : null;
                                    var baseLineTotal = ParseDecimal(line.QuantityText) * ParseDecimal(line.CostText);
                                    var lineTotal = line.IsReturn ? -baseLineTotal : (alloc?.AdjustedLineTotal ?? baseLineTotal);
                                    var adjUnit = alloc?.AdjustedUnitCost ?? ParseDecimal(line.CostText);
                                    var hasExtra = !line.IsReturn && extraCost > 0m && alloc is { ExtraPerUnit: > 0m };
                                    var recAttrs = line.Product.Attributes
                                        .Where(at => at.ShowInReceiving && !string.IsNullOrWhiteSpace(at.Value))
                                        .Take(3)
                                        .ToList();

                                    return Border(
                                        VStack(6,
                                            Grid("Auto", "*,Auto",
                                                VStack(2,
                                                    HStack(6,
                                                        Label(line.Product.Name)
                                                            .TextColor(BrandTheme.TextPrimary)
                                                            .FontSize(13)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                                        line.IsReturn
                                                            ? new PillView().Text("RETURN").Type(PillType.Warning).FontSize(9).VCenter()
                                                            : null
                                                    ),
                                                    Label($"#{line.Product.Id} · {(line.Product.IsNonStocked ? "Service" : $"{line.Product.Stock:0.##} {line.Product.Unit} in stock")}{(string.IsNullOrWhiteSpace(line.Product.Barcode) ? "" : $" · {line.Product.Barcode}")}")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                                    recAttrs.Count > 0
                                                        ? Label(string.Join(" · ", recAttrs.Select(at => $"{at.DisplayName}: {at.Value}")))
                                                            .TextColor(BrandTheme.SkySoftFg)
                                                            .FontSize(10)
                                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                                        : null
                                                ).GridColumn(0),
                                                HStack(8,
                                                    Label(line.IsReturn ? "→ Buy" : "→ Ret")
                                                        .TextColor(BrandTheme.PrimaryText)
                                                        .FontSize(10)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .OnTapped(() => UpdateLine(line.Key, isReturn: !line.IsReturn)),
                                                    Label(UiHelpers.Money(lineTotal, currency))
                                                        .TextColor(line.IsReturn ? BrandTheme.WarningSoftFg : BrandTheme.TextPrimary)
                                                        .FontSize(13)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                ).GridColumn(1)
                                            ),
                                            Grid("Auto", "Auto,*,Auto,*,Auto",
                                                Button("−", () => StepLineQty(line.Key, -1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(34)
                                                    .HeightRequest(36)
                                                    .GridColumn(0),
                                                new ShinyTextEntry()
                                                    .Placeholder($"Qty ({line.Product.Unit})")
                                                    .Text(line.QuantityText)
                                                    .OnTextChanged((_, e) => UpdateLine(line.Key, qtyText: e.NewTextValue ?? string.Empty))
                                                    .HeightRequest(40)
                                                    .Margin(4, 0)
                                                    .GridColumn(1),
                                                Button("+", () => StepLineQty(line.Key, 1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(34)
                                                    .HeightRequest(36)
                                                    .GridColumn(2),
                                                new ShinyTextEntry()
                                                    .Placeholder($"Unit Cost ({currency})")
                                                    .Text(line.CostText)
                                                    .OnTextChanged((_, e) => UpdateLine(line.Key, costText: e.NewTextValue ?? string.Empty))
                                                    .HeightRequest(40)
                                                    .Margin(8, 0, 4, 0)
                                                    .GridColumn(3),
                                                Button("×", () => RemoveLine(line.Key))
                                                    .BackgroundColor(BrandTheme.DangerSoft)
                                                    .TextColor(BrandTheme.DangerSoftFg)
                                                    .CornerRadius(7)
                                                    .WidthRequest(32)
                                                    .HeightRequest(36)
                                                    .GridColumn(4)
                                            ),
                                            !line.IsReturn && canViewCost
                                                ? ((Func<VisualNode>)(() =>
                                                {
                                                    var prevCost = line.Product.Cost ?? 0m;
                                                    var sellPrice = ParseDecimal(line.NewSellingPriceText) > 0m
                                                        ? ParseDecimal(line.NewSellingPriceText)
                                                        : line.Product.Price;
                                                    var costDeltaPct = prevCost > 0m && adjUnit > 0m
                                                        ? Math.Round((adjUnit - prevCost) / prevCost * 100m, 1)
                                                        : 0m;
                                                    var marginNeg = sellPrice > 0m && adjUnit > sellPrice;
                                                    return Grid("Auto", "*,130",
                                                        new ShinyFlexLayout(
                                                            new VisualNode?[]
                                                            {
                                                                prevCost > 0m && costDeltaPct != 0m
                                                                    ? new PillView()
                                                                        .Text(costDeltaPct > 0m ? $"+{costDeltaPct:0.#}% ↑" : $"{costDeltaPct:0.#}% ↓")
                                                                        .Type(costDeltaPct > 0m ? PillType.Warning : PillType.Success)
                                                                        .FontSize(9)
                                                                        .VCenter()
                                                                    : null,
                                                                marginNeg
                                                                    ? new PillView()
                                                                        .Text($"Margin < 0 (Sell {UiHelpers.Money(sellPrice, currency)})")
                                                                        .Type(PillType.Critical)
                                                                        .FontSize(9)
                                                                        .VCenter()
                                                                    : Label($"Sell {UiHelpers.Money(sellPrice, currency)} · Prev Cost {UiHelpers.Money(prevCost, currency)}")
                                                                        .TextColor(BrandTheme.TextMuted)
                                                                        .FontSize(10)
                                                                        .VCenter()
                                                            }.OfType<VisualNode>().ToArray())
                                                        .Wrap(FlexWrap.Wrap)
                                                        .ColumnSpacing(6)
                                                        .RowSpacing(4)
                                                        .VCenter()
                                                        .GridColumn(0),
                                                        new ShinyTextEntry()
                                                            .Placeholder("New Sell Price")
                                                            .Text(line.NewSellingPriceText)
                                                            .Keyboard(Keyboard.Numeric)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, newSellingPriceText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(40)
                                                            .GridColumn(1)
                                                    ).ColumnSpacing(6);
                                                }))()
                                                : null,
                                            hasExtra
                                                ? HStack(6,
                                                    new PillView().Text($"Adj {UiHelpers.Money(adjUnit, currency)}/u").Type(PillType.Info).FontSize(9),
                                                    Label($"+{UiHelpers.Money(alloc!.ExtraTotal, currency)} landed")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .VCenter()
                                                )
                                                : null
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(line.IsReturn ? BrandTheme.WarningSoft : BrandTheme.CardElevated)
                                    .Stroke(line.IsReturn ? BrandTheme.WarningSoftBorder : BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                })
                            )
                    ),
                    padding: 12),

                // Landed Cost Allocation expander directly below lines
                new Expander(
                    VStack(8,
                        Grid("Auto", "Auto,*",
                            Label("Extra Cost")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder("Freight, customs, labor…")
                                .Text(State.ExtraCostText)
                                .OnTextChanged((_, e) => SetState(s => s.ExtraCostText = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .Margin(10, 0, 0, 0)
                                .GridColumn(1)
                        ),
                        new ButtonGroup(
                        [
                            new ShinyButton().Text("By Value").HeightRequest(32).FontSize(11),
                            new ShinyButton().Text("By Qty").HeightRequest(32).FontSize(11),
                            new ShinyButton().Text("Equal / Line").HeightRequest(32).FontSize(11)
                        ])
                        .SelectionMode(ButtonGroupSelectionMode.Single)
                        .SelectedIndex((int)State.LandedStrategy)
                        .SelectedAppearance(ButtonAppearance.Filled)
                        .UnselectedAppearance(ButtonAppearance.Outlined)
                        .CornerRadius(8)
                        .OnSelectionChanged((_, e) => SetState(s => s.LandedStrategy = e.SelectedIndex switch
                        {
                            1 => LandedCostStrategy.ByQuantity,
                            2 => LandedCostStrategy.EqualPerLine,
                            _ => LandedCostStrategy.ByValue
                        })),
                        new ShinyFlexLayout([
                            Label($"Requested: {UiHelpers.Money(allocation.RequestedExtraCost, currency)}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11),
                            Label($"Applied: {UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)}")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold),
                            allocation.RoundingDifference != 0m
                                ? new PillView()
                                    .Text($"Drift {UiHelpers.Money(allocation.RoundingDifference, currency)}")
                                    .Type(PillType.Warning)
                                    .FontSize(9)
                                : null
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(10)
                        .RowSpacing(4)
                    )
                    .Padding(10)
                )
                .HeaderText("Landed Cost Allocation")
                .HeaderDetail(extraCost > 0m ? $"+{UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)} ({State.LandedStrategy})" : "Optional freight / customs")
                .IsExpanded(State.LandedExpanded)
                .OnExpandedChanged((_, e) => SetState(s => s.LandedExpanded = e.IsExpanded))
                .BorderColor(BrandTheme.CardBorder)
                .HeaderBackgroundColor(BrandTheme.SurfaceSubtle)
                .ContentBackgroundColor(BrandTheme.CardElevated)
                .HeaderTextColor(BrandTheme.TextPrimary)
                .HeaderDetailColor(BrandTheme.TextMuted)
            );

        VisualNode RenderReceiptSidebarContent() =>
            UiHelpers.Card(
                VStack(10,
                    Grid("Auto", "*,Auto",
                        Label("Receipt & Payment")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        selectedSupplier is not null
                            ? new PillView()
                                .Text($"Due {UiHelpers.ShortMoney(selectedSupplier.Balance, currency)}")
                                .Type(selectedSupplier.Balance > 0m ? PillType.Warning : PillType.Success)
                                .FontSize(9)
                                .GridColumn(1)
                            : null
                    ),

                    // Supplier picker + inline drawer
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label("Supplier")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(State.ShowNewSupplier ? "Cancel" : "+ New Supplier")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(26)
                                .FontSize(10)
                                .OnClicked(() => SetState(s => s.ShowNewSupplier = !s.ShowNewSupplier))
                                .GridColumn(1)
                        ),
                        State.ShowNewSupplier
                            ? Border(
                                VStack(6,
                                    new ShinyTextEntry().Placeholder("Supplier Name *").Text(State.NewSupName).OnTextChanged((_, e) => SetState(s => s.NewSupName = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                    Grid("Auto", "*,*",
                                        new ShinyTextEntry().Placeholder("Phone").Text(State.NewSupPhone).OnTextChanged((_, e) => SetState(s => s.NewSupPhone = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                        new ShinyTextEntry().Placeholder("Opening Due (− for advance)").Text(State.NewSupDueText).OnTextChanged((_, e) => SetState(s => s.NewSupDueText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                    ).ColumnSpacing(6),
                                    new ShinyButton()
                                        .Text(State.CreatingSupplier ? "Saving…" : "Save Supplier")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(State.CreatingSupplier)
                                        .IsEnabled(!string.IsNullOrWhiteSpace(State.NewSupName) && !State.CreatingSupplier)
                                        .HeightRequest(34)
                                        .HFill()
                                        .OnClicked(CreateSupplierAsync)
                                ).Padding(8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : new SupplierPicker()
                                .Items(State.Options?.Suppliers ?? [])
                                .SelectedId(State.SupplierId)
                                .Currency(currency)
                                .Placeholder("Select Supplier *")
                                .OnSelectedId(id =>
                                {
                                    SetState(s => s.SupplierId = id);
                                    PersistDraft(id, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, State.PaymentRows);
                                })
                    ),

                    // Stock location picker + inline drawer
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label("Stock Location")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(State.ShowNewLocation ? "Cancel" : "+ New Location")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(26)
                                .FontSize(10)
                                .OnClicked(() => SetState(s => s.ShowNewLocation = !s.ShowNewLocation))
                                .GridColumn(1)
                        ),
                        State.ShowNewLocation
                            ? Border(
                                Grid("Auto", "*,Auto",
                                    new ShinyTextEntry()
                                        .Placeholder("Location name…")
                                        .Text(State.NewLocName)
                                        .OnTextChanged((_, e) => SetState(s => s.NewLocName = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(State.CreatingLocation ? "Adding…" : "Add")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(State.CreatingLocation)
                                        .IsEnabled(!string.IsNullOrWhiteSpace(State.NewLocName) && !State.CreatingLocation)
                                        .HeightRequest(36)
                                        .Margin(6, 0, 0, 0)
                                        .OnClicked(CreateLocationInlineAsync)
                                        .GridColumn(1)
                                ).Padding(8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : new LocationPicker()
                                .Items(State.Options?.Locations ?? [])
                                .SelectedId(State.LocationId)
                                .Placeholder("Select Location *")
                                .OnSelectedId(id =>
                                {
                                    SetState(s => s.LocationId = id);
                                    PersistDraft(State.SupplierId, id, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, State.PaymentRows);
                                })
                    ),

                    // Admin-only Backdate (TransactionTime)
                    State.Options?.CanBackdate == true
                        ? VStack(6,
                            UiHelpers.Chip(
                                State.BackdateEnabled ? "☑ Record Historical Receipt (Backdate)" : "☐ Record Historical Receipt (Backdate)",
                                State.BackdateEnabled,
                                () => SetState(s =>
                                {
                                    var next = !s.BackdateEnabled;
                                    s.BackdateEnabled = next;
                                    if (next && !s.BackdateTime.HasValue)
                                    {
                                        s.BackdateTime = DateTime.Now;
                                    }
                                })),
                            State.BackdateEnabled
                                ? new AppDatePicker()
                                    .Label("Receipt Date & Time")
                                    .DateTimeValue(State.BackdateTime ?? DateTime.Now)
                                    .IncludeTime(true)
                                    .MaxDate(DateOnly.FromDateTime(DateTime.Today))
                                    .Compact()
                                    .OnDateTimeSelected(dt => SetState(s => s.BackdateTime = dt))
                                : null
                        )
                        : null,

                    // Invoice # + Allow Duplicate + Notes
                    VStack(6,
                        Label("Supplier Invoice #")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("Optional")
                            .Text(State.Invoice)
                            .OnTextChanged((_, e) =>
                            {
                                var v = e.NewTextValue ?? string.Empty;
                                SetState(s => s.Invoice = v);
                                PersistDraft(State.SupplierId, State.LocationId, v, State.AllowDuplicateInvoice, State.Notes, State.Lines, State.PaymentRows);
                            })
                            .HeightRequest(36),
                        UiHelpers.Chip(
                            State.AllowDuplicateInvoice ? "☑ Allow Duplicate Invoice" : "☐ Allow Duplicate Invoice",
                            State.AllowDuplicateInvoice,
                            () =>
                            {
                                var next = !State.AllowDuplicateInvoice;
                                SetState(s => s.AllowDuplicateInvoice = next);
                                PersistDraft(State.SupplierId, State.LocationId, State.Invoice, next, State.Notes, State.Lines, State.PaymentRows);
                            }).HStart(),
                        Label("Notes")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .Margin(0, 2, 0, 0),
                        new ShinyTextEntry()
                            .Placeholder(State.AllowDuplicateInvoice ? "Notes (required for duplicate)" : "Optional delivery or return notes")
                            .Text(State.Notes)
                            .OnTextChanged((_, e) =>
                            {
                                var v = e.NewTextValue ?? string.Empty;
                                SetState(s => s.Notes = v);
                                PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, v, State.Lines, State.PaymentRows);
                            })
                            .HeightRequest(36)
                    ),

                    BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),

                    // Split Payments
                    grandTotal < 0m
                        ? Border(
                            VStack(2,
                                Label("SUPPLIER RETURN CREDIT")
                                    .TextColor(BrandTheme.WarningSoftFg)
                                    .FontSize(9)
                                    .FontAttributes(FontAttributes.Bold),
                                Label($"{UiHelpers.Money(Math.Abs(grandTotal), currency)} reduces Supplier Due directly (no cash payment recorded).")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                            ).Padding(9)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : VStack(6,
                            Label("Split Payments")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyFlexLayout([
                                ..PaymentMethods.Standard.Select(m =>
                                    UiHelpers.Chip($"+ {PaymentMethods.DisplayName(m)}", false, () => AddPaymentTender(m, netPayable, totalPaid))),
                                UiHelpers.Chip("Pay Full", netPayable > 0m && totalPaid == netPayable, () => SetSingleFullPayment(netPayable)),
                                UiHelpers.Chip("Credit 0", totalPaid == 0m, () =>
                                {
                                    SetState(s => s.PaymentRows = []);
                                    PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, []);
                                })
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6),
                            State.PaymentRows.Count > 0
                                ? VStack(5,
                                    State.PaymentRows.Select(p =>
                                        Grid("Auto", "Auto,*,Auto",
                                            new PillView()
                                                .Text(PaymentMethods.DisplayName(p.Method))
                                                .Type(PillType.Info)
                                                .FontSize(10)
                                                .VCenter()
                                                .GridColumn(0),
                                            new ShinyTextEntry()
                                                .Placeholder("0.00")
                                                .Text(p.AmountText)
                                                .OnTextChanged((_, e) =>
                                                {
                                                    var next = State.PaymentRows.Select(r => r.Key == p.Key ? r with { AmountText = e.NewTextValue ?? string.Empty } : r).ToList();
                                                    SetState(s => s.PaymentRows = next);
                                                    PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, next);
                                                })
                                                .HeightRequest(34)
                                                .Margin(6, 0)
                                                .GridColumn(1),
                                            Button("×", () =>
                                            {
                                                var next = State.PaymentRows.Where(r => r.Key != p.Key).ToList();
                                                SetState(s => s.PaymentRows = next);
                                                PersistDraft(State.SupplierId, State.LocationId, State.Invoice, State.AllowDuplicateInvoice, State.Notes, State.Lines, next);
                                            })
                                                .BackgroundColor(BrandTheme.DangerSoft)
                                                .TextColor(BrandTheme.DangerSoftFg)
                                                .WidthRequest(28)
                                                .HeightRequest(32)
                                                .CornerRadius(6)
                                                .GridColumn(2)
                                        ))
                                )
                                : null
                        ),

                    // Summary box
                    Border(
                        VStack(6,
                            extraCost > 0m
                                ? UiHelpers.InfoRow("Base Items Total", UiHelpers.Money(baseTotal, currency))
                                : null,
                            extraCost > 0m
                                ? UiHelpers.InfoRow("Extra Cost Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency), BrandTheme.Info)
                                : null,
                            Grid("Auto", "*,Auto",
                                Label("GRAND TOTAL")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                Label(grandTotal < 0m ? $"−{UiHelpers.Money(Math.Abs(grandTotal), currency)}" : UiHelpers.Money(grandTotal, currency))
                                    .TextColor(grandTotal < 0m ? BrandTheme.WarningSoftFg : BrandTheme.TextPrimary)
                                    .FontSize(16)
                                    .FontAttributes(FontAttributes.Bold)
                                    .GridColumn(1)
                            ),
                            grandTotal >= 0m
                                ? Grid("Auto", "*,*",
                                    VStack(1,
                                        Label("TOTAL PAID")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(9)
                                            .FontAttributes(FontAttributes.Bold),
                                        Label(UiHelpers.Money(totalPaid, currency))
                                            .TextColor(BrandTheme.SuccessSoftFg)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(0),
                                    VStack(1,
                                        Label("ADDED TO DUE")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(9)
                                            .FontAttributes(FontAttributes.Bold),
                                        Label(UiHelpers.Money(addedToDue, currency))
                                            .TextColor(addedToDue > 0m ? BrandTheme.WarningSoftFg : BrandTheme.SuccessSoftFg)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(1)
                                ).ColumnSpacing(8)
                                : null,
                            selectedSupplier is not null
                                ? Grid("Auto", "*,Auto",
                                    Label("Supplier balance after")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(10)
                                        .GridColumn(0),
                                    Label(UiHelpers.Money(supplierBalanceAfter, currency))
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .GridColumn(1)
                                )
                                : null
                        ).Padding(10)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    new ShinyButton()
                        .Text(State.Submitting
                            ? "Posting…"
                            : grandTotal < 0m
                                ? $"Post Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                : $"Post Receiving · {UiHelpers.Money(grandTotal, currency)}")
                        .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(State.Submitting)
                        .IsEnabled(State.Lines.Count > 0 && State.SupplierId.HasValue && State.LocationId.HasValue && !State.Submitting)
                        .HeightRequest(44)
                        .HFill()
                        .OnClicked(SubmitReceiveAsync)
                ),
                padding: 14);

        VisualNode RenderRecentReceipts()
        {
            var compact = _tier == LayoutTier.Phone;
            var splitDesktop = _tier != LayoutTier.Phone;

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
                    Width = new GridLength(1.5, GridUnitType.Star),
                    ValueGetter = x => ((ReceiptRow)x).Supplier
                });
                cols.Add(new()
                {
                    Title = "Total",
                    PropertyName = nameof(ReceiptRow.Total),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Total,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Due",
                    PropertyName = nameof(ReceiptRow.Id),
                    Width = new GridLength(0.95, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Total - ((ReceiptRow)x).Paid,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                    CellStyle = x => x is ReceiptRow r
                        ? new DataGridCellStyle
                        {
                            TextColor = (r.Total - r.Paid) > 0m ? BrandTheme.Warning : BrandTheme.Success,
                            FontAttributes = (r.Total - r.Paid) > 0m ? FontAttributes.Bold : FontAttributes.None
                        }
                        : null
                });
                return cols;
            }

            if (!splitDesktop && State.SelectedReceiptId.HasValue)
            {
                return new PurchaseReceiptPanel()
                    .ReceiptId(State.SelectedReceiptId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.SelectedReceiptId = null))
                    .WithKey($"receiving:receipts:detail:{State.SelectedReceiptId.Value}");
            }

            var filteredReceipts = string.IsNullOrWhiteSpace(State.ReceiptSearch)
                ? State.RecentReceipts
                : State.RecentReceipts.Where(r =>
                    r.Number.Contains(State.ReceiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)
                    || r.Supplier.Contains(State.ReceiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var recTotalSum = filteredReceipts.Sum(r => r.Total);
            var recPaidSum = filteredReceipts.Sum(r => r.Paid);
            var recDueSum = recTotalSum - recPaidSum;

            var gridNode = Grid("Auto,Auto,*", "*",
                VStack(8,
                    Grid("Auto", "*,Auto",
                        Label($"Recent Receipts ({filteredReceipts.Count})")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text(State.LoadingReceipts ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(State.LoadingReceipts)
                            .HeightRequest(34)
                            .OnClicked(LoadRecentReceiptsAsync)
                            .GridColumn(1)
                    ),
                    new ShinyTextEntry()
                        .Placeholder("Search receipt # or supplier…")
                        .Text(State.ReceiptSearch)
                        .OnTextChanged((_, e) => SetState(s => s.ReceiptSearch = e.NewTextValue ?? string.Empty))
                        .HeightRequest(40)
                ).GridRow(0),

                Grid("Auto", "*,*,*",
                    UiHelpers.KpiTile("Total", UiHelpers.ShortMoney(recTotalSum, currency), $"{filteredReceipts.Count} receipts", BrandTheme.Primary, compact).GridColumn(0),
                    UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(recPaidSum, currency), "Settled", BrandTheme.Success, compact).GridColumn(1),
                    UiHelpers.KpiTile("Due", UiHelpers.ShortMoney(recDueSum, currency), "Outstanding", recDueSum > 0 ? BrandTheme.Warning : BrandTheme.Success, compact).GridColumn(2)
                ).ColumnSpacing(8).GridRow(1),

                new ShinyDataGrid<ReceiptRow>()
                    .ItemsSource(filteredReceipts)
                    .Columns($"receiving:receipts:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReceiptCols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(State.LoadingReceipts)
                    .EmptyText("No purchase receipts match")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) SetState(s => s.SelectedReceiptId = row.Id);
                    })
                    .GridRow(2)
            ).RowSpacing(10);

            if (splitDesktop && State.SelectedReceiptId.HasValue)
            {
                return Grid("*", "1.05*,1.15*",
                    gridNode.GridColumn(0),
                    new PurchaseReceiptPanel()
                        .ReceiptId(State.SelectedReceiptId.Value)
                        .Tier(_tier)
                        .OnClose(() => SetState(s => s.SelectedReceiptId = null))
                        .GridColumn(1)
                ).ColumnSpacing(14).WithKey($"receiving:receipts:split:{State.SelectedReceiptId.Value}");
            }

            return gridNode.WithKey("receiving:receipts:list");
        }

        VisualNode RenderPurchaseBody()
        {
            if (stackLayout)
            {
                return ScrollView(
                    VStack(12,
                        RenderItemsFirstLeftContent(),
                        RenderReceiptSidebarContent()
                    )
                    .Padding(0, 0, 0, 16)
                );
            }

            return Grid("*", $"*,{sidebarWidth:0}",
                ScrollView(
                    Grid(RenderItemsFirstLeftContent()).Padding(0, 0, 4, 16)
                ).GridColumn(0),
                ScrollView(
                    Grid(RenderReceiptSidebarContent()).Padding(0, 0, 0, 16)
                ).GridColumn(1)
            ).ColumnSpacing(14);
        }

        return Grid("*", "*",
            Grid("Auto,Auto,Auto,*", "*",
                new ButtonGroup(
                [
                    new ShinyButton().Text("New Purchase").HeightRequest(38).FontSize(12),
                    new ShinyButton().Text("Recent Receipts").HeightRequest(38).FontSize(12)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(State.Mode == "receipts" ? 1 : 0)
                .SelectedAppearance(ButtonAppearance.Filled)
                .UnselectedAppearance(ButtonAppearance.Outlined)
                .CornerRadius(10)
                .HFill()
                .OnSelectionChanged((_, e) =>
                {
                    var next = e.SelectedIndex == 1 ? "receipts" : "receive";
                    if (next != State.Mode)
                    {
                        SetState(s => s.Mode = next);
                        if (next == "receipts")
                        {
                            _ = LoadRecentReceiptsAsync();
                        }
                    }
                })
                .GridRow(0),

                State.LastPostedLabels is { } labelBatch
                    ? Border(
                        Grid("Auto", "*,Auto,Auto",
                            Label($"Posted #{labelBatch.Number} · Print barcode labels for {labelBatch.Lines.Count} line(s)?")
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Print Barcode Labels")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(32)
                                .OnClicked(() => _ = PrintPostedLabelsAsync(labelBatch))
                                .GridColumn(1),
                            Button("×", () => SetState(s => s.LastPostedLabels = null))
                                .BackgroundColor(Colors.Transparent)
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .WidthRequest(28)
                                .HeightRequest(32)
                                .GridColumn(2)
                        ).Padding(12, 8)
                    )
                    .BackgroundColor(BrandTheme.SuccessSoft)
                    .Stroke(BrandTheme.SuccessSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    .Margin(0, 8, 0, 0)
                    .GridRow(1)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

                State.Error is not null
                    ? UiHelpers.ErrorBanner(State.Error).Margin(0, 8, 0, 0).GridRow(2)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(2),

                Grid("*", "*",
                    (State.Mode == "receipts" ? RenderRecentReceipts() : RenderPurchaseBody())
                        .WithKey($"receiving:{State.Mode}")
                )
                .Margin(0, 10, 0, 0)
                .GridRow(3)
            )
            .Padding(pad),

            State.ShowCameraScanner
                ? new BarcodeScannerModal()
                    .Title("Scan Item to Receive")
                    .ContinuousDefault(true)
                    .OnScanned(code => _ = HandleCameraBarcodeAsync(code))
                    .OnClose(() => SetState(s => s.ShowCameraScanner = false))
                    .WithKey("receiving:scanner")
                : null
        )
        .OnSizeChanged((sender, _) =>
        {
            if (sender is Microsoft.Maui.Controls.VisualElement ve && ve.Width > 0 && Math.Abs(ve.Width - State.ContainerWidth) > 20)
            {
                var w = ve.Width;
                UiDispatch.OnMainThread(() =>
                {
                    if (_mounted) SetState(s => s.ContainerWidth = w);
                });
            }
        });
    }
}
