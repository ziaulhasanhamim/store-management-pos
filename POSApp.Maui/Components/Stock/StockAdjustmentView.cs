using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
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
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

public sealed partial class StockAdjustmentView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IStockAdjustmentClient _adjClient;
    [Inject] IReceivingClient _receivingClient;
    [Inject] ICatalogClient _catalogClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private sealed record AdjLine(StockAdjustmentProduct Product, string QtyText, string CostText);

    private static readonly StockAdjustmentReason[] AllReasons =
    [
        StockAdjustmentReason.OpeningOrFound,
        StockAdjustmentReason.Damaged,
        StockAdjustmentReason.Expired,
        StockAdjustmentReason.PromotionalGift,
        StockAdjustmentReason.StoreUse,
        StockAdjustmentReason.LossShrinkage
    ];

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockAdjustmentView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static bool TryParseSigned(string? text, out decimal value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0m;
            return false;
        }
        return decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    private static decimal ParseSignedOrZero(string? text) =>
        TryParseSigned(text, out var v) ? v : 0m;

    private static decimal ParseNonNegCost(string? text) =>
        decimal.TryParse(text?.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    private static string ReasonLabel(StockAdjustmentReason reason) => reason switch
    {
        StockAdjustmentReason.Damaged => "Damaged",
        StockAdjustmentReason.Expired => "Expired",
        StockAdjustmentReason.PromotionalGift => "Promo / Gift",
        StockAdjustmentReason.StoreUse => "Store Use",
        StockAdjustmentReason.LossShrinkage => "Loss / Shrinkage",
        StockAdjustmentReason.OpeningOrFound => "Opening / Found",
        _ => reason.ToString()
    };

    private static Border Badge(string text, Color fg, Color bg, double fontSize = 11, Color? border = null) =>
        Border(
            Label(text)
                .TextColor(fg)
                .FontSize(fontSize)
                .FontAttributes(FontAttributes.Bold)
                .LineBreakMode(LineBreakMode.NoWrap)
                .Padding(9, 4)
        )
        .BackgroundColor(bg)
        .Stroke(border ?? Colors.Transparent)
        .StrokeThickness(border is not null ? 1 : 0)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
        .VCenter();

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var pad = _tier == LayoutTier.Phone ? 12 : 18;
        var isPhone = _tier == LayoutTier.Phone;
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (activeTab, setActiveTab) = UseState("new"); // new | history
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (workingDate, setWorkingDate) = UseState(today);

        var (reason, setReason) = UseState(StockAdjustmentReason.OpeningOrFound);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (searchResults, setSearchResults) = UseState<IReadOnlyList<StockAdjustmentProduct>>([]);
        var (searching, setSearching) = UseState(false);

        var (lines, setLines) = UseState<List<AdjLine>>([]);
        var (notes, setNotes) = UseState(string.Empty);
        var (submitting, setSubmitting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (history, setHistory) = UseState<IReadOnlyList<StockAdjustmentHistory>>([]);
        var (historyPage, setHistoryPage) = UseState(1);
        var (histFromText, setHistFromText) = UseState(string.Empty);
        var (histToText, setHistToText) = UseState(string.Empty);
        var (histLocFilter, setHistLocFilter) = UseState<string?>(null);
        var (histReasonFilter, setHistReasonFilter) = UseState<StockAdjustmentReason?>(null);
        var (loadingHistory, setLoadingHistory) = UseState(false);
        var (selectedDetail, setSelectedDetail) = UseState<StockAdjustmentDetail?>(null);
        var (loadingDetail, setLoadingDetail) = UseState(false);
        var (showAdminEdit, setShowAdminEdit) = UseState(false);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        // Inline + New Item quick-create state
        var (showNewItem, setShowNewItem) = UseState(false);
        var (newItemName, setNewItemName) = UseState(string.Empty);
        var (newItemBarcode, setNewItemBarcode) = UseState(string.Empty);
        var (newItemPrice, setNewItemPrice) = UseState(string.Empty);
        var (newItemCost, setNewItemCost) = UseState(string.Empty);
        var (creatingItem, setCreatingItem) = UseState(false);

        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);
        var (searchFocused, setSearchFocused) = UseState(false);
        var blurCtsRef = UseRef<CancellationTokenSource?>(null);
        var locationLocked = lines.Count > 0;

        void HandleSearchFocus()
        {
            RequestCancellation.CancelSlot(blurCtsRef);
            setSearchFocused(true);
        }

        async Task HandleSearchUnfocusAsync()
        {
            var cts = RequestCancellation.Replace(blurCtsRef, out var token);
            var completed = await RequestCancellation.DelayAsync(180, token);
            RequestCancellation.ReleaseOwned(blurCtsRef, cts);
            if (completed && !token.IsCancellationRequested)
            {
                setSearchFocused(false);
            }
        }

        async Task LoadLocationsAsync()
        {
            var locsTask = _catalogClient.GetLocationsAsync(CancellationToken.None).ToResultAsync();
            var optsTask = _receivingClient.OptionsAsync().ToResultAsync();
            await Task.WhenAll(locsTask, optsTask);

            var locRes = await locsTask;
            if (!mountedRef.Current) return;
            if (locRes.IsFailure)
            {
                if (!locRes.IsCanceled()) setError($"Unable to load locations. {locRes.UserMessage()}");
                return;
            }

            var recvRes = await optsTask;
            if (locRes.TryGetOk(out var locData) && locData is not null)
            {
                setLocations(locData.Locations);
                if (!locationId.HasValue)
                {
                    setLocationId(locData.SelectedLocationId ?? locData.Locations.FirstOrDefault()?.Id);
                }
            }
            if (recvRes.TryGetOk(out var recvData) && recvData?.WorkingDate is { } wd)
            {
                setWorkingDate(wd);
            }
        }

        async Task LoadHistoryAsync()
        {
            setLoadingHistory(true);
            var res = await _adjClient.HistoryAsync(1, 50).ToResultAsync();
            if (!mountedRef.Current) return;
            setLoadingHistory(false);
            if (res.TryGetOk(out var hist) && hist is not null)
            {
                setHistory(hist.Items);
            }
        }

        async Task InspectAdjustmentAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            setLoadingDetail(true);
            setError(null);
            var res = await _adjClient.ReadAsync(id, ct).ToResultAsync(ct);
            RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setLoadingDetail(false);
                    setError($"Unable to load adjustment #{id}. {res.UserMessage()}");
                }
                return;
            }
            setLoadingDetail(false);
            if (res.TryGetOk(out var detail))
            {
                setSelectedDetail(detail);
            }
        }

        async Task SearchProductsAsync(int locId, string q, bool immediate = false)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (!immediate && !await RequestCancellation.DelayAsync(220, ct)) return (IReadOnlyList<StockAdjustmentProduct>?)null;
                if (ct.IsCancellationRequested) return null;
                if (mountedRef.Current) setSearching(true);
                return await _adjClient.SearchAsync(locId, q.Trim(), ct);
            }, ct);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setSearching(false);
                    setError(res.UserMessage());
                }
                return;
            }
            setSearching(false);
            if (res.TryGetOk(out var results) && results is not null)
            {
                setSearchResults(results);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadLocationsAsync();
            _ = LoadHistoryAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
                RequestCancellation.CancelSlot(blurCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (locationId is { } locId && locId > 0)
            {
                _ = SearchProductsAsync(locId, searchText, immediate: true);
            }
        }, [locationId ?? 0]);

        decimal LineValue(AdjLine l) =>
            decimal.Round(ParseSignedOrZero(l.QtyText) * ParseNonNegCost(l.CostText), 2, MidpointRounding.AwayFromZero);

        var additionsValue = lines.Where(l => ParseSignedOrZero(l.QtyText) > 0m).Sum(LineValue);
        var reductionsValue = lines.Where(l => ParseSignedOrZero(l.QtyText) < 0m).Sum(LineValue);
        var totalImpact = lines.Sum(LineValue);
        var totalUnits = lines.Sum(l => ParseSignedOrZero(l.QtyText));
        var selectedLocationName = locationId.HasValue
            ? locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Select location"
            : "Select location";

        void AddLine(StockAdjustmentProduct product)
        {
            setError(null);
            var step = reason == StockAdjustmentReason.OpeningOrFound ? 1m : -1m;
            var next = new List<AdjLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == product.Id);
            if (idx >= 0)
            {
                var nextQty = ParseSignedOrZero(next[idx].QtyText) + step;
                next[idx] = next[idx] with { QtyText = nextQty.ToString("0.###", CultureInfo.InvariantCulture) };
            }
            else
            {
                next.Add(new AdjLine(product, step.ToString("0.###", CultureInfo.InvariantCulture), product.Cost.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            setLines(next);
            if (!string.IsNullOrEmpty(searchText) && locationId.HasValue)
            {
                setSearchText(string.Empty);
                _ = SearchProductsAsync(locationId.Value, string.Empty, immediate: true);
            }
            _essentials.HapticClick();
        }

        void TrySelectLocation(int locId)
        {
            if (locationId == locId) return;
            if (locationLocked)
            {
                _ = _toaster?.WarningAsync("Clear or remove all adjustment lines before changing the stock location.");
                return;
            }
            setLocationId(locId);
        }

        void UpdateLineQty(int productId, string qtyText) =>
            setLines(lines.Select(l => l.Product.Id == productId ? l with { QtyText = qtyText } : l).ToList());

        void StepLineQty(AdjLine line, decimal delta)
        {
            var next = ParseSignedOrZero(line.QtyText) + delta;
            UpdateLineQty(line.Product.Id, next.ToString("0.###", CultureInfo.InvariantCulture));
            _essentials.HapticClick();
        }

        async Task PostAdjustmentAsync()
        {
            if (submitting || !locationId.HasValue) return;
            if (lines.Count == 0)
            {
                setError("Add at least one item to post a stock adjustment.");
                return;
            }
            foreach (var line in lines)
            {
                if (!TryParseSigned(line.QtyText, out var q) || q == 0m)
                {
                    if (_toaster is not null)
                    {
                        await _toaster.WarningAsync($"Enter a non-zero quantity (+/-) for {line.Product.Name}.");
                    }
                    return;
                }
                if (!line.Product.AllowFractionUnit && decimal.Truncate(q) != q)
                {
                    if (_toaster is not null)
                    {
                        await _toaster.WarningAsync($"{line.Product.Name} only allows whole quantities.");
                    }
                    return;
                }
            }

            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Post Stock Adjustment?",
                    $"Location: {selectedLocationName}\nReason: {ReasonLabel(reason)}\nLines: {lines.Count}\nNet Impact: {UiHelpers.Money(totalImpact, currency)}",
                    "Post Adjustment",
                    "Cancel");
                if (!ok) return;
            }

            setSubmitting(true);
            setError(null);
            var entries = lines.Select(l => new StockAdjustmentEntry(
                l.Product.Id,
                ParseSignedOrZero(l.QtyText),
                ParseNonNegCost(l.CostText))
            {
                Reason = reason
            }).ToList();

            var cmd = new StockAdjustmentCommand(
                RequestId: Guid.NewGuid(),
                LocationId: locationId.Value,
                Date: workingDate,
                Notes: notes.Trim(),
                Items: entries)
            {
                Reason = reason
            };

            var res = await _adjClient.CreateAsync(cmd).ToResultAsync();
            if (!mountedRef.Current) return;
            setSubmitting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    var msg = res.UserMessage();
                    setError($"Adjustment failed. {msg}");
                    if (_toaster is not null) await _toaster.DangerAsync(msg);
                }
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticLongPress();
            setLines([]);
            setNotes(string.Empty);
            setSearchText(string.Empty);
            _ = LoadHistoryAsync();
            if (_toaster is not null && res.TryGetOk(out var created) && created is not null)
            {
                await _toaster.SuccessAsync($"Stock adjustment #{created.Id} posted ({created.ItemCount} items)");
            }
        }

        Border RenderTopTabBar()
        {
            VisualNode TabItem(string key, string label)
            {
                var active = activeTab == key;
                return Border(
                    VStack(0,
                        Label(label)
                            .TextColor(active ? BrandTheme.PrimarySoftFg : BrandTheme.TextSecondary)
                            .FontSize(13)
                            .FontAttributes(active ? FontAttributes.Bold : FontAttributes.None)
                            .HCenter()
                            .VCenter()
                            .Padding(16, 11),
                        BoxView()
                            .HeightRequest(2.5)
                            .Color(active ? BrandTheme.Primary : Colors.Transparent)
                            .HFill()
                    )
                )
                .BackgroundColor(active ? BrandTheme.PrimarySoft : Colors.Transparent)
                .StrokeThickness(0)
                .OnTapped(() =>
                {
                    if (activeTab == key) return;
                    setActiveTab(key);
                    if (key == "history")
                    {
                        setSelectedDetail(null);
                        _ = LoadHistoryAsync();
                    }
                });
            }

            return Border(
                Grid("Auto", "*,*",
                    TabItem("new", lines.Count > 0 ? $"New Adjustment ({lines.Count})" : "New Adjustment").GridColumn(0),
                    TabItem("history", history.Count > 0 ? $"Adjustment History ({history.Count})" : "Adjustment History").GridColumn(1)
                )
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
        }

        VisualNode RenderItemsPane()
        {
            var hasQuery = !string.IsNullOrWhiteSpace(searchText);
            var showMatches = searchFocused;
            var matchHeight = hasQuery
                ? Math.Min(230d, Math.Max(64d, searchResults.Count * 54d + 8d))
                : Math.Min(200d, Math.Max(64d, searchResults.Count * 54d + 8d));

            return UiHelpers.Card(
                Grid("Auto,Auto,Auto,*,Auto", "*",
                    Grid("Auto", "*,Auto",
                        HStack(8,
                            Label("Items")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            Badge($"{lines.Count}", BrandTheme.TextSecondary, BrandTheme.SurfaceSubtle, 11)
                        ).VCenter().GridColumn(0),
                        lines.Count > 0
                            ? new ShinyButton()
                                .Text("Clear all")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Text)
                                .HeightRequest(30)
                                .FontSize(11)
                                .OnClicked(() => setLines([]))
                                .GridColumn(1)
                            : Label("Positive (+) adds stock · Negative (−) reduces stock")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                                .GridColumn(1)
                    )
                    .Margin(0, 0, 0, 10)
                    .GridRow(0),

                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry()
                            .Placeholder(locationId.HasValue ? "Search name, barcode or ID" : "Select a location first")
                            .Text(searchText)
                            .OnFocused(HandleSearchFocus)
                            .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                            .OnTextChanged((_, e) =>
                            {
                                if (!locationId.HasValue) return;
                                var q = e.NewTextValue ?? string.Empty;
                                if (q != searchText && !string.IsNullOrEmpty(q))
                                {
                                    HandleSearchFocus();
                                }
                                setSearchText(q);
                                _ = SearchProductsAsync(locationId.Value, q, immediate: false);
                            })
                            .HeightRequest(40)
                            .GridColumn(0),
                        hasQuery
                            ? Button("×", () =>
                            {
                                setSearchText(string.Empty);
                                if (locationId.HasValue)
                                {
                                    _ = SearchProductsAsync(locationId.Value, string.Empty, immediate: true);
                                }
                            })
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .TextColor(BrandTheme.TextSecondary)
                            .WidthRequest(38)
                            .HeightRequest(40)
                            .CornerRadius(8)
                            .Padding(0)
                            .Margin(6, 0, 0, 0)
                            .GridColumn(1)
                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                    )
                    .Margin(0, 0, 0, 8)
                    .GridRow(1),

                    (showMatches
                        ? (VisualNode)Border(
                            searching && searchResults.Count == 0
                                ? Label("Searching…")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(12)
                                    .Padding(12)
                                : searchResults.Count == 0
                                    ? Label("No matching products.")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(12)
                                        .Padding(12)
                                    : ScrollView(
                                        VStack(0,
                                            searchResults.Select(prod =>
                                            {
                                                var meta = $"#{prod.Id} · {(string.IsNullOrWhiteSpace(prod.Barcode) ? "No barcode" : prod.Barcode)} · {prod.Unit}";
                                                return Border(
                                                    Grid("Auto", "*,Auto,Auto",
                                                        VStack(1,
                                                            Label(prod.Name)
                                                                .TextColor(BrandTheme.TextPrimary)
                                                                .FontSize(12)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                                            Label(meta)
                                                                .TextColor(BrandTheme.TextMuted)
                                                                .FontSize(10)
                                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                                        )
                                                        .VCenter()
                                                        .GridColumn(0),
                                                        canViewCost
                                                            ? Label(UiHelpers.Money(prod.Cost, currency))
                                                                .TextColor(BrandTheme.TextSecondary)
                                                                .FontSize(11)
                                                                .VCenter()
                                                                .Margin(8, 0)
                                                                .GridColumn(1)
                                                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1),
                                                        Label("+ Add")
                                                            .TextColor(BrandTheme.PrimarySoftFg)
                                                            .FontSize(11)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .VCenter()
                                                            .GridColumn(2)
                                                    )
                                                    .Padding(12, 8)
                                                )
                                                .BackgroundColor(BrandTheme.CardSurface)
                                                .Stroke(BrandTheme.CardBorder)
                                                .StrokeThickness(0.5)
                                                .OnTapped(() => AddLine(prod));
                                            })
                                        )
                                    )
                        )
                        .HeightRequest(matchHeight)
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        .Margin(0, 0, 0, 10)
                        : BoxView().WidthRequest(0).HeightRequest(0))
                        .GridRow(2),

                    (lines.Count == 0
                        ? (VisualNode)UiHelpers.EmptyState("No adjustment lines", "Search for an item above to adjust stock.")
                        : Grid("Auto,*", "*",
                            !isPhone
                                ? Grid("Auto", canViewCost ? "2.1*,1.3*,1.0*,1.0*,36" : "2.4*,1.4*,36",
                                    Label("ITEM / BARCODE").TextColor(BrandTheme.TextMuted).FontSize(10).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                    Label("QTY (+/-)").TextColor(BrandTheme.TextMuted).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.Center).GridColumn(1),
                                    canViewCost
                                        ? Label($"UNIT COST ({currency})").TextColor(BrandTheme.TextMuted).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(2)
                                        : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                                    canViewCost
                                        ? Label($"TOTAL ({currency})").TextColor(BrandTheme.TextMuted).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(3)
                                        : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                                    BoxView().WidthRequest(0).HeightRequest(0).GridColumn(canViewCost ? 4 : 2)
                                )
                                .ColumnSpacing(8)
                                .Padding(8, 0, 8, 6)
                                : BoxView().WidthRequest(0).HeightRequest(0),

                            ScrollView(
                                VStack(6,
                                    lines.Select(line =>
                                    {
                                        var qty = ParseSignedOrZero(line.QtyText);
                                        var valid = TryParseSigned(line.QtyText, out var parsed) && parsed != 0m
                                            && (line.Product.AllowFractionUnit || decimal.Truncate(parsed) == parsed);
                                        var total = LineValue(line);
                                        var qtyColor = qty < 0m ? BrandTheme.DangerSoftFg : qty > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextMuted;
                                        var meta = $"#{line.Product.Id} · {(string.IsNullOrWhiteSpace(line.Product.Barcode) ? "No barcode" : line.Product.Barcode)} · {line.Product.Unit}";

                                        var qtyControl = Grid("Auto", "30,*,30",
                                            Button("−", () => StepLineQty(line, -1m))
                                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .CornerRadius(6)
                                                .WidthRequest(30)
                                                .HeightRequest(34)
                                                .Padding(0)
                                                .GridColumn(0),
                                            new ShinyTextEntry()
                                                .Placeholder("+/-")
                                                .Text(line.QtyText)
                                                .OnTextChanged((_, e) => UpdateLineQty(line.Product.Id, e.NewTextValue ?? string.Empty))
                                                .HeightRequest(34)
                                                .Margin(4, 0)
                                                .GridColumn(1),
                                            Button("+", () => StepLineQty(line, 1m))
                                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .CornerRadius(6)
                                                .WidthRequest(30)
                                                .HeightRequest(34)
                                                .Padding(0)
                                                .GridColumn(2)
                                        );

                                        var removeBtn = Button("×", () => setLines(lines.Where(l => l.Product.Id != line.Product.Id).ToList()))
                                            .BackgroundColor(BrandTheme.DangerSoft)
                                            .TextColor(BrandTheme.DangerSoftFg)
                                            .WidthRequest(32)
                                            .HeightRequest(34)
                                            .CornerRadius(7)
                                            .Padding(0);

                                        if (isPhone)
                                        {
                                            return Border(
                                                VStack(6,
                                                    Grid("Auto", "*,Auto",
                                                        VStack(1,
                                                            Label(line.Product.Name)
                                                                .TextColor(BrandTheme.TextPrimary)
                                                                .FontSize(12)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                                            Label(meta)
                                                                .TextColor(BrandTheme.TextMuted)
                                                                .FontSize(10)
                                                        ).GridColumn(0),
                                                        removeBtn.GridColumn(1)
                                                    ),
                                                    Grid("Auto", canViewCost ? "1.4*,1*" : "*",
                                                        qtyControl.GridColumn(0),
                                                        canViewCost
                                                            ? new ShinyTextEntry()
                                                                .Placeholder("Unit cost")
                                                                .Text(line.CostText)
                                                                .OnTextChanged((_, e) => setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { CostText = e.NewTextValue ?? string.Empty } : l).ToList()))
                                                                .HeightRequest(34)
                                                                .Margin(6, 0, 0, 0)
                                                                .GridColumn(1)
                                                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0)
                                                    ),
                                                    Grid("Auto", "*,Auto",
                                                        !valid
                                                            ? Label(line.Product.AllowFractionUnit ? "Enter non-zero qty" : "Whole non-zero qty")
                                                                .TextColor(BrandTheme.DangerSoftFg)
                                                                .FontSize(10)
                                                                .GridColumn(0)
                                                            : Label(qty > 0 ? "Addition (+)" : "Reduction (−)")
                                                                .TextColor(qtyColor)
                                                                .FontSize(10)
                                                                .GridColumn(0),
                                                        canViewCost
                                                            ? Label(UiHelpers.Money(total, currency))
                                                                .TextColor(qtyColor)
                                                                .FontSize(12)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .GridColumn(1)
                                                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                                                    )
                                                ).Padding(10)
                                            )
                                            .BackgroundColor(BrandTheme.CardElevated)
                                            .Stroke(BrandTheme.CardBorder)
                                            .StrokeThickness(1)
                                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                                        }

                                        return Border(
                                            Grid("Auto", canViewCost ? "2.1*,1.3*,1.0*,1.0*,36" : "2.4*,1.4*,36",
                                                VStack(1,
                                                    Label(line.Product.Name)
                                                        .TextColor(BrandTheme.TextPrimary)
                                                        .FontSize(12)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                                    Label(!valid ? $"{meta} · {(line.Product.AllowFractionUnit ? "Non-zero qty required" : "Whole non-zero qty")}" : meta)
                                                        .TextColor(!valid ? BrandTheme.DangerSoftFg : BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                                ).VCenter().GridColumn(0),
                                                qtyControl.VCenter().GridColumn(1),
                                                canViewCost
                                                    ? new ShinyTextEntry()
                                                        .Placeholder("Cost")
                                                        .Text(line.CostText)
                                                        .OnTextChanged((_, e) => setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { CostText = e.NewTextValue ?? string.Empty } : l).ToList()))
                                                        .HeightRequest(34)
                                                        .VCenter()
                                                        .GridColumn(2)
                                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                                                canViewCost
                                                    ? Label(UiHelpers.Money(total, currency))
                                                        .TextColor(qtyColor)
                                                        .FontSize(12)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .HorizontalTextAlignment(TextAlignment.End)
                                                        .VCenter()
                                                        .GridColumn(3)
                                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                                                removeBtn.VCenter().GridColumn(canViewCost ? 4 : 2)
                                            ).ColumnSpacing(8).Padding(8)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                                    })
                                )
                            ).GridRow(1)
                        ).GridRow(3))
                        .GridRow(3),

                    (lines.Count > 0
                        ? (VisualNode)Border(
                            Grid("Auto", "*,Auto",
                                Label($"Total · {lines.Count} {(lines.Count == 1 ? "item" : "items")} ({totalUnits:+0.###;-0.###;0} units)")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                canViewCost
                                    ? Label($"{(totalImpact > 0 ? "+" : "")}{UiHelpers.Money(totalImpact, currency)}")
                                        .TextColor(totalImpact < 0m ? BrandTheme.DangerSoftFg : totalImpact > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(1)
                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                            )
                        )
                        .Padding(10, 10, 10, 0)
                        .Margin(0, 8, 0, 0)
                        : BoxView().WidthRequest(0).HeightRequest(0))
                        .GridRow(4)
                ),
                padding: 16);
        }

        VisualNode RenderSidebar() =>
            UiHelpers.Card(
                ScrollView(
                    VStack(14,
                        Grid("Auto", "*,Auto",
                            Label("Stock Adjustment")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            locationLocked
                                ? Badge("Location locked", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft, 10, BrandTheme.WarningSoftBorder).GridColumn(1)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                        ),

                        VStack(6,
                            Label("Stock location")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            locationLocked
                                ? Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label(selectedLocationName)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold),
                                            Label("Clear items to change location")
                                                .TextColor(BrandTheme.WarningSoftFg)
                                                .FontSize(10)
                                        ).GridColumn(0),
                                        Badge("Locked", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft, 10, BrandTheme.WarningSoftBorder).GridColumn(1)
                                    )
                                )
                                .Padding(12, 9)
                                .BackgroundColor(BrandTheme.WarningSoft)
                                .Stroke(BrandTheme.WarningSoftBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                .OnTapped(() =>
                                {
                                    if (_toaster is not null)
                                    {
                                        _ = _toaster.WarningAsync("Clear or remove all adjustment lines before changing the stock location.");
                                    }
                                })
                                : new ShinyFlexLayout([
                                    ..locations.Select(loc =>
                                        UiHelpers.Chip(loc.Name, locationId == loc.Id, () => TrySelectLocation(loc.Id)))
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(6)
                                .RowSpacing(6)
                        ),

                        VStack(6,
                            Label("Working date")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            Grid("Auto", "34,*,34,Auto",
                                Button("−", () => setWorkingDate(workingDate.AddDays(-1)))
                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .CornerRadius(7)
                                    .WidthRequest(34)
                                    .HeightRequest(36)
                                    .Padding(0)
                                    .GridColumn(0),
                                Border(
                                    Label(workingDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture))
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HCenter()
                                        .VCenter()
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(7))
                                .HeightRequest(36)
                                .Margin(6, 0)
                                .GridColumn(1),
                                Button("+", () =>
                                {
                                    var next = workingDate.AddDays(1);
                                    if (next <= today) setWorkingDate(next);
                                })
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .TextColor(workingDate < today ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                                .IsEnabled(workingDate < today)
                                .CornerRadius(7)
                                .WidthRequest(34)
                                .HeightRequest(36)
                                .Padding(0)
                                .GridColumn(2),
                                workingDate != today
                                    ? Button("Today", () => setWorkingDate(today))
                                        .BackgroundColor(BrandTheme.PrimarySoft)
                                        .TextColor(BrandTheme.PrimarySoftFg)
                                        .CornerRadius(7)
                                        .FontSize(11)
                                        .HeightRequest(36)
                                        .Padding(10, 0)
                                        .Margin(6, 0, 0, 0)
                                        .GridColumn(3)
                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(3)
                            )
                        ),

                        VStack(6,
                            Label("Reason")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyFlexLayout([
                                ..AllReasons.Select(r =>
                                    UiHelpers.Chip(ReasonLabel(r), reason == r, () => setReason(r)))
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6)
                        ),

                        VStack(6,
                            Label("Notes")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyTextEntry()
                                .Placeholder("e.g. Existing stock from previous software")
                                .Text(notes)
                                .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                        ),

                        Border(
                            VStack(6,
                                Label("FINANCIAL IMPACT")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold),
                                UiHelpers.InfoRow("Items", $"{lines.Count}"),
                                canViewCost && additionsValue > 0m
                                    ? UiHelpers.InfoRow("Additions (+)", $"+{UiHelpers.Money(additionsValue, currency)}", BrandTheme.SuccessSoftFg)
                                    : BoxView().WidthRequest(0).HeightRequest(0),
                                canViewCost && reductionsValue < 0m
                                    ? UiHelpers.InfoRow("Reductions (−)", UiHelpers.Money(reductionsValue, currency), BrandTheme.DangerSoftFg)
                                    : BoxView().WidthRequest(0).HeightRequest(0),
                                BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),
                                canViewCost
                                    ? UiHelpers.InfoRow(
                                        "Net change",
                                        $"{(totalImpact > 0m ? "+" : "")}{UiHelpers.Money(totalImpact, currency)}",
                                        totalImpact < 0m ? BrandTheme.DangerSoftFg : totalImpact > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                    : UiHelpers.InfoRow("Net units", $"{totalUnits:+0.###;-0.###;0}")
                            )
                        )
                        .Padding(12)
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                        new ShinyButton()
                            .Text(submitting ? "Posting…" : "Post Adjustment")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(submitting)
                            .IsEnabled(lines.Count > 0 && locationId.HasValue && !submitting)
                            .HeightRequest(44)
                            .HFill()
                            .OnClicked(PostAdjustmentAsync),

                        Label("No supplier invoice or payment. Use positive quantities to add stock or negative quantities to reduce it. Average cost updates when adding stock.")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.WordWrap),

                        new ShinyButton()
                            .Text(showNewItem ? "Cancel New Item" : "+ New Item")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(34)
                            .HStart()
                            .OnClicked(() => setShowNewItem(!showNewItem)),

                        showNewItem
                            ? Border(
                                VStack(6,
                                    Label("Quick-Create Product").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                    new ShinyTextEntry().Placeholder("Product name *").Text(newItemName).OnTextChanged((_, e) => setNewItemName(e.NewTextValue ?? string.Empty)).HeightRequest(38),
                                    new ShinyTextEntry().Placeholder("Barcode (optional)").Text(newItemBarcode).OnTextChanged((_, e) => setNewItemBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(38),
                                    Grid("Auto", "*,*",
                                        new ShinyTextEntry().Placeholder("Selling Price").Text(newItemPrice).OnTextChanged((_, e) => setNewItemPrice(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(0),
                                        new ShinyTextEntry().Placeholder("Cost Price").Text(newItemCost).OnTextChanged((_, e) => setNewItemCost(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(1)
                                    ).ColumnSpacing(6),
                                    new ShinyButton()
                                        .Text(creatingItem ? "Creating…" : "Create Item")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(creatingItem)
                                        .HeightRequest(36)
                                        .OnClicked(CreateQuickItemAsync)
                                ).Padding(10)
                            ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                            : null
                    )
                ),
                padding: 16);

        async Task CreateQuickItemAsync()
        {
            if (creatingItem) return;
            var name = newItemName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a product name.");
                return;
            }
            setCreatingItem(true); setError(null);
            var optsRes = await _receivingClient.OptionsAsync().ToResultAsync();
            var catsRes = await _catalogClient.GetCategoriesAsync().ToResultAsync();
            var supId = optsRes.TryGetOk(out var o) ? o?.Suppliers.FirstOrDefault()?.Id ?? 0 : 0;
            var catId = catsRes.TryGetOk(out var c) ? c?.FirstOrDefault()?.Id ?? 0 : 0;
            if (supId <= 0 || catId <= 0)
            {
                setCreatingItem(false);
                setError("Create at least one category and supplier first.");
                return;
            }
            var res = await _receivingClient.SaveProductAsync(new ProductInput
            {
                Name = name,
                Barcode = string.IsNullOrWhiteSpace(newItemBarcode) ? null : newItemBarcode.Trim(),
                GenerateBarcodeWhenEmpty = string.IsNullOrWhiteSpace(newItemBarcode),
                Unit = "piece",
                SellingPrice = ParseNonNegCost(newItemPrice),
                CostPrice = ParseNonNegCost(newItemCost),
                CategoryId = catId,
                SupplierId = supId
            }).ToResultAsync();
            if (!mountedRef.Current) return;
            setCreatingItem(false);
            if (res.IsFailure)
            {
                setError(res.UserMessage("Could not create item."));
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            setShowNewItem(false);
            setNewItemName(string.Empty);
            setNewItemBarcode(string.Empty);
            setNewItemPrice(string.Empty);
            setNewItemCost(string.Empty);
            if (_toaster is not null) await _toaster.SuccessAsync($"Created '{name}' — search or add it above.");
        }

        VisualNode RenderHistoryDetailView(StockAdjustmentDetail d)
        {
            if (showAdminEdit)
            {
                return Grid("*", "*",
                    new RecordEditModal()
                        .Kind("stock-adjustment")
                        .RecordId(d.Id)
                        .Tier(_tier)
                        .OnClose(() => setShowAdminEdit(false))
                        .OnChanged(_result =>
                        {
                            setShowAdminEdit(false);
                            setSelectedDetail(null);
                            _ = LoadHistoryAsync();
                        })
                ).WithKey($"adj:admin-edit:{d.Id}");
            }
            var netVal = d.Items.Sum(i => i.Quantity * i.UnitCost);
            return Grid("Auto,Auto,*,Auto", "*",
                UiHelpers.Card(
                    Grid("Auto", "Auto,*,Auto,Auto",
                        new ShinyButton()
                            .Text("← Back to History")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => setSelectedDetail(null))
                            .VCenter()
                            .GridColumn(0),
                        VStack(2,
                            Label($"Stock Adjustment #{d.Id}")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"{d.Location} · {d.Date:dd MMM yyyy} · {ReasonLabel(d.Reason)} · by {d.CreatedBy}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        )
                        .Margin(12, 0)
                        .VCenter()
                        .GridColumn(1),
                        canManageUsers
                            ? new ShinyButton()
                                .Text("Edit / Void Record")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .Margin(0, 0, 8, 0)
                                .OnClicked(() => setShowAdminEdit(true))
                                .VCenter()
                                .GridColumn(2)
                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(2),
                        canViewCost
                            ? Badge(
                                $"{(netVal > 0m ? "+" : "")}{UiHelpers.Money(netVal, currency)}",
                                netVal < 0m ? BrandTheme.DangerSoftFg : netVal > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextSecondary,
                                netVal < 0m ? BrandTheme.DangerSoft : netVal > 0m ? BrandTheme.SuccessSoft : BrandTheme.SurfaceSubtle,
                                12,
                                netVal < 0m ? BrandTheme.DangerSoftBorder : netVal > 0m ? BrandTheme.SuccessSoftBorder : BrandTheme.CardBorder)
                                .GridColumn(3)
                            : Badge($"{d.Items.Count} items", BrandTheme.TextSecondary, BrandTheme.SurfaceSubtle, 11).GridColumn(3)
                    ),
                    padding: 14)
                    .Margin(0, 0, 0, 10)
                    .GridRow(0),

                !string.IsNullOrWhiteSpace(d.Notes)
                    ? Border(
                        Label($"Notes: {d.Notes}")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                            .Padding(12)
                    )
                    .BackgroundColor(BrandTheme.CardElevated)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                    .Margin(0, 0, 0, 10)
                    .GridRow(1)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

                new ShinyDataGrid<StockAdjustmentLine>()
                    .ItemsSource(d.Items)
                    .Columns($"adj:detail:{d.Id}:{canViewCost}:{BrandTheme.IsDark}:{currency}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Product", Width = new GridLength(2.2, GridUnitType.Star), ValueGetter = x => ((StockAdjustmentLine)x).Product.Name },
                            new() { Title = "Barcode", Width = new GridLength(1.1, GridUnitType.Star), NullText = "—", ValueGetter = x => ((StockAdjustmentLine)x).Product.Barcode },
                            new() { Title = "Reason", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ReasonLabel(((StockAdjustmentLine)x).Reason) },
                            new()
                            {
                                Title = "Qty",
                                Width = new GridLength(0.9, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockAdjustmentLine)x).Quantity,
                                TextFormatter = v => v is decimal q ? $"{q:+0.###;-0.###;0}" : "—",
                                CellStyle = x =>
                                {
                                    var q = ((StockAdjustmentLine)x).Quantity;
                                    return q < 0m
                                        ? new DataGridCellStyle { TextColor = BrandTheme.DangerSoftFg, FontAttributes = FontAttributes.Bold }
                                        : new DataGridCellStyle { TextColor = BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold };
                                }
                            }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Unit Cost",
                                Width = new GridLength(1.0, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockAdjustmentLine)x).UnitCost,
                                TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—"
                            });
                            cols.Add(new()
                            {
                                Title = "Total",
                                Width = new GridLength(1.1, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockAdjustmentLine)x).Quantity * ((StockAdjustmentLine)x).UnitCost,
                                TextFormatter = v => v is decimal t ? $"{(t > 0m ? "+" : "")}{UiHelpers.Money(t, currency)}" : "—",
                                CellStyle = x =>
                                {
                                    var t = ((StockAdjustmentLine)x).Quantity * ((StockAdjustmentLine)x).UnitCost;
                                    return t < 0m
                                        ? new DataGridCellStyle { TextColor = BrandTheme.DangerSoftFg, FontAttributes = FontAttributes.Bold }
                                        : new DataGridCellStyle { TextColor = BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold };
                                }
                            });
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.None)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(isPhone)
                    .EmptyText("No line items")
                    .GridRow(2),

                Border(
                    Grid("Auto", "*,Auto",
                        Label($"{d.Items.Count} adjusted {(d.Items.Count == 1 ? "line" : "lines")} · Recorded {d.CreatedAt.LocalDateTime:dd MMM yyyy, HH:mm}")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(0),
                        canViewCost
                            ? Label($"Net Impact: {(netVal > 0m ? "+" : "")}{UiHelpers.Money(netVal, currency)}")
                                .TextColor(netVal < 0m ? BrandTheme.DangerSoftFg : netVal > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                            : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                    ).Padding(12)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                .Margin(0, 10, 0, 0)
                .GridRow(3)
            );
        }

        VisualNode RenderHistoryTab()
        {
            if (loadingDetail)
            {
                return UiHelpers.Card(
                    new SkeletonView(UiHelpers.EmptyState("Loading adjustment…", "Fetching line items."))
                        .IsBusy(true)
                        .ItemCount(4)
                        .BaseColor(BrandTheme.SurfaceSubtle),
                    padding: 16)
                    .WithKey("adj:detail:loading");
            }

            if (selectedDetail is not null)
            {
                return RenderHistoryDetailView(selectedDetail).WithKey($"adj:detail:{selectedDetail.Id}");
            }

            var hasFrom = DateOnly.TryParseExact(histFromText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fromD);
            var hasTo = DateOnly.TryParseExact(histToText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var toD);
            var filteredHist = history.Where(h =>
            {
                if (hasFrom && h.Date < fromD) return false;
                if (hasTo && h.Date > toD) return false;
                if (!string.IsNullOrWhiteSpace(histLocFilter) && !string.Equals(h.Location, histLocFilter, StringComparison.OrdinalIgnoreCase)) return false;
                if (histReasonFilter.HasValue && h.Reason != histReasonFilter.Value) return false;
                return true;
            }).ToList();
            const int histPageSize = 25;
            var totalHistPages = Math.Max(1, (int)Math.Ceiling(filteredHist.Count / (double)histPageSize));
            var safeHistPage = Math.Clamp(historyPage, 1, totalHistPages);
            var pageSlice = filteredHist.Skip((safeHistPage - 1) * histPageSize).Take(histPageSize).ToList();

            return Grid("Auto,Auto,*,Auto", "*",
                Grid("Auto", "*,Auto",
                    VStack(1,
                        Label($"Adjustment History ({filteredHist.Count})")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Click any row to open the full-width adjustment detail view.")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                    ).VCenter().GridColumn(0),
                    new ShinyButton()
                        .Text("Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .OnClicked(() => _ = LoadHistoryAsync())
                        .VCenter()
                        .GridColumn(1)
                )
                .Margin(0, 0, 0, 8)
                .GridRow(0),

                new ShinyFlexLayout([
                    new ShinyTextEntry().Placeholder("From YYYY-MM-DD").Text(histFromText).OnTextChanged((_, e) => { setHistFromText(e.NewTextValue ?? string.Empty); setHistoryPage(1); }).WidthRequest(132).HeightRequest(34),
                    new ShinyTextEntry().Placeholder("To YYYY-MM-DD").Text(histToText).OnTextChanged((_, e) => { setHistToText(e.NewTextValue ?? string.Empty); setHistoryPage(1); }).WidthRequest(132).HeightRequest(34),
                    UiHelpers.Chip("All Locations", histLocFilter is null, () => { setHistLocFilter(null); setHistoryPage(1); }),
                    ..history.Select(h => h.Location).Distinct().OrderBy(n => n).Select(loc => UiHelpers.Chip(loc, histLocFilter == loc, () => { setHistLocFilter(loc); setHistoryPage(1); })),
                    UiHelpers.Chip("All Reasons", !histReasonFilter.HasValue, () => { setHistReasonFilter(null); setHistoryPage(1); }),
                    ..AllReasons.Select(r => UiHelpers.Chip(ReasonLabel(r), histReasonFilter == r, () => { setHistReasonFilter(r); setHistoryPage(1); }))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4).Margin(0, 0, 0, 8).GridRow(1),

                new ShinyDataGrid<StockAdjustmentHistory>()
                    .ItemsSource(pageSlice)
                    .Columns($"adj:hist:{_tier}:{canViewCost}:{BrandTheme.IsDark}:{currency}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "#", Width = new GridLength(0.65, GridUnitType.Star), ValueGetter = x => $"#{((StockAdjustmentHistory)x).Id}" },
                            new() { Title = "Date", Width = new GridLength(0.95, GridUnitType.Star), ValueGetter = x => ((StockAdjustmentHistory)x).Date.ToString("dd MMM yyyy") },
                            new() { Title = "Location", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((StockAdjustmentHistory)x).Location },
                            new() { Title = "Reason", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ReasonLabel(((StockAdjustmentHistory)x).Reason) },
                            new() { Title = "Items", Width = new GridLength(0.65, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockAdjustmentHistory)x).ItemCount }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Net Value",
                                Width = new GridLength(1.1, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockAdjustmentHistory)x).Value,
                                TextFormatter = v => v is decimal d ? $"{(d > 0m ? "+" : "")}{UiHelpers.Money(d, currency)}" : "—",
                                CellStyle = x =>
                                {
                                    var val = ((StockAdjustmentHistory)x).Value;
                                    return val < 0m
                                        ? new DataGridCellStyle { TextColor = BrandTheme.DangerSoftFg, FontAttributes = FontAttributes.Bold }
                                        : val > 0m
                                            ? new DataGridCellStyle { TextColor = BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold }
                                            : new DataGridCellStyle { TextColor = BrandTheme.TextSecondary };
                                }
                            });
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(isPhone)
                    .IsLoading(loadingHistory)
                    .EmptyText("No stock adjustments posted yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) _ = InspectAdjustmentAsync(row.Id);
                    })
                    .GridRow(2),
                totalHistPages > 1
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safeHistPage > 1).OnClicked(() => setHistoryPage(safeHistPage - 1)).GridColumn(0),
                        Label($"Page {safeHistPage} of {totalHistPages}").TextColor(BrandTheme.TextMuted).FontSize(11).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safeHistPage < totalHistPages).OnClicked(() => setHistoryPage(safeHistPage + 1)).GridColumn(2)
                    ).Margin(0, 8, 0, 0).GridRow(3)
                    : BoxView().HeightRequest(0).GridRow(3)
            ).WithKey("adj:history");
        }

        VisualNode RenderNewTab() =>
            (isPhone
                ? (VisualNode)ScrollView(
                    VStack(12,
                        RenderItemsPane(),
                        RenderSidebar()
                    )
                )
                : Grid("*", "*,340",
                    RenderItemsPane().GridColumn(0),
                    RenderSidebar().GridColumn(1)
                ).ColumnSpacing(16))
            .WithKey("adj:new");

        return Grid("Auto,Auto,*", "*",
            RenderTopTabBar().Margin(0, 0, 0, 12).GridRow(0),

            error is not null
                ? UiHelpers.ErrorBanner(error).Margin(0, 0, 0, 10).GridRow(1)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

            (activeTab == "history" ? RenderHistoryTab() : RenderNewTab()).GridRow(2)
        )
        .Padding(pad);
    }
}
