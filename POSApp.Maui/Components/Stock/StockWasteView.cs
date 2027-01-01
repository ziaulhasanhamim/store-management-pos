using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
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

/// <summary>
/// Dedicated Damage &amp; Waste recording screen submitting negative-quantity StockAdjustmentCommand.
/// </summary>
public sealed partial class StockWasteView : HookComponent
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

    private sealed record WasteLine(StockAdjustmentProduct Product, string QtyText, string CostText, StockAdjustmentReason Reason);

    private static readonly StockAdjustmentReason[] WasteReasons =
    [
        StockAdjustmentReason.Damaged,
        StockAdjustmentReason.Expired,
        StockAdjustmentReason.PromotionalGift,
        StockAdjustmentReason.StoreUse,
        StockAdjustmentReason.LossShrinkage
    ];

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockWasteView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static decimal ParseNonNeg(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    private static string ReasonLabel(StockAdjustmentReason reason) => reason switch
    {
        StockAdjustmentReason.Damaged => "Damaged",
        StockAdjustmentReason.Expired => "Expired",
        StockAdjustmentReason.PromotionalGift => "Promo / Gift",
        StockAdjustmentReason.StoreUse => "Store Use",
        StockAdjustmentReason.LossShrinkage => "Loss / Shrinkage",
        _ => reason.ToString()
    };

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var pad = _tier == LayoutTier.Phone ? 12 : 18;
        var sidebarWidth = _tier == LayoutTier.Tablet ? 310 : 340;

        var (tab, setTab) = UseState("record"); // record | history
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (dateText, setDateText) = UseState(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (defaultReason, setDefaultReason) = UseState(StockAdjustmentReason.Damaged);
        var (searchResults, setSearchResults) = UseState<IReadOnlyList<StockAdjustmentProduct>>([]);
        var (searching, setSearching) = UseState(false);
        var (searchQuery, setSearchQuery) = UseState(string.Empty);

        var (lines, setLines) = UseState<List<WasteLine>>([]);
        var (notes, setNotes) = UseState(string.Empty);
        var (submitting, setSubmitting) = UseState(false);

        var (history, setHistory) = UseState<IReadOnlyList<StockAdjustmentHistory>>([]);
        var (historyPage, setHistoryPage) = UseState(1);
        var (histFromText, setHistFromText) = UseState(string.Empty);
        var (histToText, setHistToText) = UseState(string.Empty);
        var (histLocFilter, setHistLocFilter) = UseState<string?>(null);
        var (histReasonFilter, setHistReasonFilter) = UseState<StockAdjustmentReason?>(null);
        var (loadingHist, setLoadingHist) = UseState(false);
        var (selectedDetail, setSelectedDetail) = UseState<StockAdjustmentDetail?>(null);
        var (loadingDetail, setLoadingDetail) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var queryRef = UseRef(string.Empty);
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

        DateOnly ParseWorkingDate() =>
            DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d
                : DateOnly.FromDateTime(DateTime.Today);

        async Task LoadHistoryAsync()
        {
            setLoadingHist(true);
            var res = await _adjClient.HistoryAsync(1, 50).ToResultAsync();
            if (!mountedRef.Current) return;
            setLoadingHist(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to load history. {res.UserMessage()}");
                return;
            }
            if (res.TryGetOk(out var hist) && hist is not null)
            {
                var wasteRows = hist.Items
                    .Where(h => h.Reason != StockAdjustmentReason.OpeningOrFound || h.Value < 0m)
                    .ToList();
                setHistory(wasteRows);
            }
        }

        async Task LoadOptionsAsync()
        {
            var locsTask = _catalogClient.GetLocationsAsync(CancellationToken.None).ToResultAsync();
            var optsTask = _receivingClient.OptionsAsync().ToResultAsync();
            await Task.WhenAll(locsTask, optsTask, LoadHistoryAsync());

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
                setDateText(wd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            setError(null);
        }

        async Task SearchProductsAsync(int locId, string q, CancellationToken ct)
        {
            setSearching(true);
            var res = await _adjClient.SearchAsync(locId, q.Trim(), ct).ToResultAsync(ct);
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

        async Task DebouncedSearchAsync(int locId, string q)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            _ = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await SearchProductsAsync(locId, q, ct);
            }, ct);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadDetailAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var token);
            setLoadingDetail(true);
            setError(null);
            var res = await _adjClient.ReadAsync(id, token).ToResultAsync(token);
            RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            if (!mountedRef.Current || token.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setLoadingDetail(false);
                    setError(res.UserMessage());
                }
                return;
            }
            setLoadingDetail(false);
            if (res.TryGetOk(out var detail))
            {
                setSelectedDetail(detail);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadOptionsAsync();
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
            if (!locationId.HasValue) return;
            _ = DebouncedSearchAsync(locationId.Value, queryRef.Current);
        }, [locationId ?? 0]);

        var selectedLocation = locations.FirstOrDefault(l => l.Id == locationId);

        void WarnLocationLocked()
        {
            if (_toaster is not null)
            {
                _ = _toaster.WarningAsync("Remove or post existing write-off lines before changing stock location.");
            }
        }

        void TrySelectLocation(int? nextId)
        {
            if (locationLocked && nextId != locationId)
            {
                WarnLocationLocked();
                return;
            }
            setLocationId(nextId);
            setSearchQuery(string.Empty);
            queryRef.Current = string.Empty;
        }

        void AddLine(StockAdjustmentProduct product)
        {
            setError(null);
            var next = new List<WasteLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == product.Id);
            if (idx >= 0)
            {
                var q = ParseNonNeg(next[idx].QtyText) + 1m;
                next[idx] = next[idx] with { QtyText = q.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            else
            {
                next.Add(new WasteLine(
                    product,
                    "1",
                    product.Cost.ToString("0.##", CultureInfo.InvariantCulture),
                    defaultReason));
            }
            setLines(next);
            _essentials.HapticClick();
        }

        void StepLineQty(int productId, decimal delta)
        {
            var next = new List<WasteLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == productId);
            if (idx < 0) return;
            var cur = ParseNonNeg(next[idx].QtyText) + delta;
            if (cur <= 0m) next.RemoveAt(idx);
            else next[idx] = next[idx] with { QtyText = cur.ToString("0.##", CultureInfo.InvariantCulture) };
            setLines(next);
        }

        var totalUnits = lines.Sum(l => ParseNonNeg(l.QtyText));
        var totalLoss = lines.Sum(l => ParseNonNeg(l.QtyText) * ParseNonNeg(l.CostText));

        async Task SubmitWasteAsync()
        {
            if (submitting || !locationId.HasValue) return;
            if (lines.Count == 0 || lines.Any(l => ParseNonNeg(l.QtyText) <= 0m))
            {
                setError("Add at least one item with a quantity greater than 0.");
                return;
            }
            if (!DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var chosenDate))
            {
                if (_toaster is not null) await _toaster.WarningAsync("Enter a valid date (YYYY-MM-DD).");
                return;
            }
            var locName = selectedLocation?.Name ?? "Location";
            if (_dialogs is not null)
            {
                var lossLine = canViewCost ? $"\nEstimated Loss: {UiHelpers.Money(totalLoss, currency)}" : "";
                var ok = await _dialogs.Confirm(
                    "Record Damage & Waste?",
                    $"Write off {totalUnits:0.##} unit(s) across {lines.Count} line(s) at {locName} on {chosenDate:yyyy-MM-dd}?{lossLine}",
                    "Record Waste",
                    "Cancel");
                if (!ok) return;
            }

            setSubmitting(true); setError(null);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var dominantReason = lines
                    .GroupBy(l => l.Reason)
                    .OrderByDescending(g => g.Sum(x => ParseNonNeg(x.QtyText) * ParseNonNeg(x.CostText)))
                    .First().Key;
                var entries = lines.Select(l => new StockAdjustmentEntry(
                    l.Product.Id,
                    -ParseNonNeg(l.QtyText),
                    ParseNonNeg(l.CostText))
                {
                    Reason = l.Reason
                }).ToList();

                var cmd = new StockAdjustmentCommand(
                    RequestId: Guid.NewGuid(),
                    LocationId: locationId.Value,
                    Date: chosenDate,
                    Notes: notes.Trim(),
                    Items: entries)
                {
                    Reason = dominantReason
                };

                return await _adjClient.CreateAsync(cmd);
            });
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                setSubmitting(false);
                if (!res.IsCanceled()) setError($"Unable to record waste. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticLongPress();
            setLines([]);
            setNotes(string.Empty);
            await LoadHistoryAsync();
            setSubmitting(false);
            if (_toaster is not null && res.TryGetOk(out var created) && created is not null)
            {
                await _toaster.SuccessAsync($"Waste recorded (#{created.Id}, {created.ItemCount} item(s))");
            }
        }

        VisualNode RenderMatchList()
        {
            var visible = searchResults.Take(30).ToList();
            if (searching && visible.Count == 0)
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
                    Label(string.IsNullOrWhiteSpace(searchQuery) ? "Type to search products to write off" : "No matching products")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(12)
                        .Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            return Border(
                ScrollView(
                    VStack(0,
                        visible.Select(prod =>
                        {
                            var meta = string.IsNullOrWhiteSpace(prod.Barcode)
                                ? prod.Unit
                                : $"{prod.Barcode} · {prod.Unit}";
                            return Border(
                                Grid("Auto", "*,Auto",
                                    VStack(2,
                                        Label(prod.Name)
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        Label(canViewCost ? $"{meta} · Cost {UiHelpers.Money(prod.Cost, currency)}" : meta)
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(10)
                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                    )
                                    .VCenter()
                                    .GridColumn(0),
                                    new PillView()
                                        .Text("Write off")
                                        .Type(PillType.Critical)
                                        .FontSize(10)
                                        .VCenter()
                                        .Margin(8, 0, 0, 0)
                                        .GridColumn(1)
                                )
                                .Padding(10, 7)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(0.5)
                            .OnTapped(() => AddLine(prod));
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

        VisualNode RenderRecordLeftContent() =>
            VStack(12,
                // Search / scan product card
                UiHelpers.Card(
                    VStack(8,
                        Label("Search product or scan barcode to write off")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("Type product name or scan barcode…")
                            .Text(searchQuery)
                            .OnFocused(HandleSearchFocus)
                            .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                            .OnTextChanged((_, e) =>
                            {
                                var q = e.NewTextValue ?? string.Empty;
                                var changed = q != queryRef.Current;
                                queryRef.Current = q;
                                setSearchQuery(q);
                                if (changed && !string.IsNullOrEmpty(q))
                                {
                                    HandleSearchFocus();
                                }
                                if (locationId.HasValue)
                                {
                                    _ = DebouncedSearchAsync(locationId.Value, q);
                                }
                            })
                            .HeightRequest(40),
                        searchFocused ? RenderMatchList() : null
                    ),
                    padding: 12),

                // Items to write off editor
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label($"Items to write off ({lines.Count})")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            lines.Count > 0
                                ? new ShinyButton()
                                    .Text("Clear All")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(28)
                                    .FontSize(10)
                                    .OnClicked(() => setLines([]))
                                    .GridColumn(1)
                                : null
                        ),

                        lines.Count == 0
                            ? UiHelpers.EmptyState("No items queued", "Search or scan a product above to record damage, expiry, or promotional sample.")
                            : VStack(8,
                                lines.Select(line =>
                                {
                                    var qty = ParseNonNeg(line.QtyText);
                                    var cost = ParseNonNeg(line.CostText);
                                    var lineLoss = qty * cost;
                                    return Border(
                                        VStack(6,
                                            Grid("Auto", "*,Auto",
                                                VStack(1,
                                                    Label(line.Product.Name)
                                                        .TextColor(BrandTheme.TextPrimary)
                                                        .FontSize(13)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                                    Label(string.IsNullOrWhiteSpace(line.Product.Barcode) ? line.Product.Unit : $"{line.Product.Barcode} · {line.Product.Unit}")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                ).GridColumn(0),
                                                canViewCost
                                                    ? Label($"−{UiHelpers.Money(lineLoss, currency)}")
                                                        .TextColor(BrandTheme.DangerSoftFg)
                                                        .FontSize(13)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .GridColumn(1)
                                                    : new PillView()
                                                        .Text($"−{qty:0.###}")
                                                        .Type(PillType.Critical)
                                                        .FontSize(10)
                                                        .VCenter()
                                                        .GridColumn(1)
                                            ),
                                            new ShinyFlexLayout([
                                                ..WasteReasons.Select(r =>
                                                    UiHelpers.Chip(ReasonLabel(r), line.Reason == r, () =>
                                                        setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { Reason = r } : l).ToList())))
                                            ])
                                            .Wrap(FlexWrap.Wrap)
                                            .ColumnSpacing(4)
                                            .RowSpacing(4),
                                            Grid("Auto", canViewCost ? "Auto,*,Auto,*,Auto" : "Auto,*,Auto,Auto",
                                                Button("−", () => StepLineQty(line.Product.Id, -1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(32)
                                                    .HeightRequest(34)
                                                    .GridColumn(0),
                                                new ShinyTextEntry()
                                                    .Placeholder($"Qty ({line.Product.Unit})")
                                                    .Text(line.QtyText)
                                                    .OnTextChanged((_, e) => setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { QtyText = e.NewTextValue ?? string.Empty } : l).ToList()))
                                                    .HeightRequest(40)
                                                    .Margin(4, 0)
                                                    .GridColumn(1),
                                                Button("+", () => StepLineQty(line.Product.Id, 1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(32)
                                                    .HeightRequest(34)
                                                    .GridColumn(2),
                                                canViewCost
                                                    ? new ShinyTextEntry()
                                                        .Placeholder($"Unit Cost ({currency})")
                                                        .Text(line.CostText)
                                                        .OnTextChanged((_, e) => setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { CostText = e.NewTextValue ?? string.Empty } : l).ToList()))
                                                        .HeightRequest(40)
                                                        .Margin(8, 0, 4, 0)
                                                        .GridColumn(3)
                                                    : null,
                                                Button("×", () => setLines(lines.Where(l => l.Product.Id != line.Product.Id).ToList()))
                                                    .BackgroundColor(BrandTheme.DangerSoft)
                                                    .TextColor(BrandTheme.DangerSoftFg)
                                                    .WidthRequest(30)
                                                    .HeightRequest(34)
                                                    .CornerRadius(7)
                                                    .GridColumn(canViewCost ? 4 : 3)
                                            )
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                                })
                            ),

                        lines.Count > 0 && canViewCost
                            ? Grid("Auto", "*,Auto",
                                Label("Total Financial Loss (Deducted from Profit):")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                Label($"−{UiHelpers.Money(totalLoss, currency)}")
                                    .TextColor(BrandTheme.DangerSoftFg)
                                    .FontSize(15)
                                    .FontAttributes(FontAttributes.Bold)
                                    .GridColumn(1)
                            ).Margin(0, 4, 0, 0)
                            : null
                    ),
                    padding: 12)
            );

        VisualNode RenderRecordSidebarContent() =>
            UiHelpers.Card(
                VStack(10,
                    Label("Write-off Summary")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),

                    // Stock location (locked when lines.Count > 0)
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label("Stock Location")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            locationLocked
                                ? new PillView().Text("Location locked").Type(PillType.Warning).FontSize(9).GridColumn(1)
                                : null
                        ),
                        locationLocked
                            ? Border(
                                Grid("Auto", "*,Auto",
                                    Label(selectedLocation?.Name ?? "Selected location")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(0),
                                    Label("Locked")
                                        .TextColor(BrandTheme.WarningSoftFg)
                                        .FontSize(10)
                                        .VCenter()
                                        .GridColumn(1)
                                ).Padding(10, 8)
                            )
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .Stroke(BrandTheme.WarningSoftBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            .OnTapped(WarnLocationLocked)
                            : new SearchablePicker<Lookup>()
                                .Items(locations)
                                .IdSelector(l => l.Id)
                                .LabelSelector(l => l.Name)
                                .SelectedId(locationId)
                                .Placeholder("Select Location *")
                                .SearchPlaceholder("Search locations…")
                                .OnSelectedId(TrySelectLocation)
                    ),

                    // Write-off Date
                    VStack(6,
                        Label("Write-off Date")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("YYYY-MM-DD")
                            .Text(dateText)
                            .OnTextChanged((_, e) => setDateText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Today", ParseWorkingDate() == DateOnly.FromDateTime(DateTime.Today), () =>
                                setDateText(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
                            UiHelpers.Chip("Yesterday", ParseWorkingDate() == DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), () =>
                                setDateText(DateOnly.FromDateTime(DateTime.Today.AddDays(-1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(6)
                        .RowSpacing(6)
                    ),

                    // Default Reason
                    VStack(6,
                        Label("Default Reason (for new lines)")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyFlexLayout([
                            ..WasteReasons.Select(r =>
                                UiHelpers.Chip(ReasonLabel(r), defaultReason == r, () => setDefaultReason(r)))
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(6)
                        .RowSpacing(6)
                    ),

                    // Notes
                    VStack(6,
                        Label("Notes / Explanation")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("e.g. Broken in storage, batch expired…")
                            .Text(notes)
                            .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
                    ),

                    BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),

                    // Summary metrics
                    Border(
                        VStack(6,
                            Grid("Auto", "*,Auto",
                                Label("Products").TextColor(BrandTheme.TextMuted).FontSize(11).GridColumn(0),
                                Label($"{lines.Count} item(s)").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(1)
                            ),
                            Grid("Auto", "*,Auto",
                                Label("Total units").TextColor(BrandTheme.TextMuted).FontSize(11).GridColumn(0),
                                Label($"{totalUnits:0.###}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(1)
                            ),
                            canViewCost
                                ? Grid("Auto", "*,Auto",
                                    Label("Total Financial Loss").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                    Label($"−{UiHelpers.Money(totalLoss, currency)}").TextColor(BrandTheme.DangerSoftFg).FontSize(15).FontAttributes(FontAttributes.Bold).GridColumn(1)
                                ).Margin(0, 4, 0, 0)
                                : null
                        ).Padding(10)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    // Accounting impact note
                    Border(
                        Label(canViewCost
                            ? $"Accounting Impact: Items are removed from inventory. {UiHelpers.Money(totalLoss, currency)} is deducted from Net Profit under Stock Loss / Variance."
                            : "Accounting Impact: Items are removed from inventory and logged under Stock Loss / Variance.")
                            .TextColor(BrandTheme.DangerSoftFg)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.WordWrap)
                            .Padding(10, 8)
                    )
                    .BackgroundColor(BrandTheme.DangerSoft)
                    .Stroke(BrandTheme.DangerSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    new ShinyButton()
                        .Text(submitting ? "Recording…" : "Record Waste")
                        .Type(ButtonType.Critical)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(submitting)
                        .IsEnabled(lines.Count > 0 && locationId.HasValue && !submitting)
                        .HeightRequest(44)
                        .HFill()
                        .OnClicked(SubmitWasteAsync)
                ),
                padding: 14);

        VisualNode RenderRecordTab()
        {
            if (_tier == LayoutTier.Phone)
            {
                return ScrollView(
                    VStack(12,
                        RenderRecordLeftContent(),
                        RenderRecordSidebarContent()
                    )
                    .Padding(0, 0, 0, 16)
                );
            }

            return Grid("*", $"*,{sidebarWidth}",
                ScrollView(
                    Grid(RenderRecordLeftContent()).Padding(0, 0, 4, 16)
                ).GridColumn(0),
                ScrollView(
                    Grid(RenderRecordSidebarContent()).Padding(0, 0, 0, 16)
                ).GridColumn(1)
            ).ColumnSpacing(14);
        }

        VisualNode RenderDetailView(StockAdjustmentDetail d)
        {
            var detailTotal = d.Items.Sum(i => Math.Abs(i.Quantity) * i.UnitCost);
            return ScrollView(
                UiHelpers.Card(
                    VStack(12,
                        Grid("Auto", "Auto,*,Auto",
                            new ShinyButton()
                                .Text("← Back to History")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(34)
                                .FontSize(12)
                                .OnClicked(() => setSelectedDetail(null))
                                .GridColumn(0),
                            VStack(1,
                                Label($"Waste Write-Off #{d.Id}")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(15)
                                    .FontAttributes(FontAttributes.Bold),
                                Label($"{d.Location} · {d.Date:yyyy-MM-dd} · {ReasonLabel(d.Reason)} · by {d.CreatedBy}")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                            )
                            .Margin(12, 0)
                            .VCenter()
                            .GridColumn(1),
                            canViewCost
                                ? new PillView()
                                    .Text($"−{UiHelpers.Money(detailTotal, currency)}")
                                    .Type(PillType.Critical)
                                    .FontSize(11)
                                    .VCenter()
                                    .GridColumn(2)
                                : null
                        ),

                        !string.IsNullOrWhiteSpace(d.Notes)
                            ? Border(
                                Label($"Notes: {d.Notes}")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                                    .Padding(10, 8)
                            )
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .StrokeThickness(0)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : null,

                        BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),

                        Label($"Line Items ({d.Items.Count})")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold),

                        VStack(6,
                            d.Items.Select(item =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(2,
                                            Label(item.Product.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold),
                                            Label($"{ReasonLabel(item.Reason)} · Qty {item.Quantity:0.###} {item.Product.Unit}")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(11)
                                        ).GridColumn(0),
                                        canViewCost
                                            ? VStack(1,
                                                Label(UiHelpers.Money(item.Quantity * item.UnitCost, currency))
                                                    .TextColor(BrandTheme.DangerSoftFg)
                                                    .FontSize(13)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HorizontalTextAlignment(TextAlignment.End),
                                                Label($"@ {UiHelpers.Money(item.UnitCost, currency)}")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10)
                                                    .HorizontalTextAlignment(TextAlignment.End)
                                            )
                                            .VCenter()
                                            .GridColumn(1)
                                            : null
                                    ).Padding(10)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)))
                        )
                    ),
                    padding: 14)
            );
        }

        VisualNode RenderHistoryTab()
        {
            if (loadingDetail)
            {
                return UiHelpers.Card(
                    new SkeletonView(UiHelpers.EmptyState("Loading details…", "Fetching write-off line items."))
                        .IsBusy(true)
                        .ItemCount(4)
                        .BaseColor(BrandTheme.SurfaceSubtle),
                    padding: 14)
                    .WithKey("waste:history:loading");
            }

            if (selectedDetail is not null)
            {
                return RenderDetailView(selectedDetail)
                    .WithKey($"waste:history:detail:{selectedDetail.Id}");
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

            var totalHistLoss = filteredHist.Sum(h => h.Value);
            return Grid("Auto,Auto,Auto,*,Auto", "*",
                Grid("Auto", "*,Auto",
                    VStack(2,
                        Label("Recent Write-Offs")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        Label($"{filteredHist.Count} record(s) · Tap a row to inspect full details")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                    ).VCenter().GridColumn(0),
                    new ShinyButton()
                        .Text(loadingHist ? "…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loadingHist)
                        .HeightRequest(34)
                        .OnClicked(() => _ = LoadHistoryAsync())
                        .GridColumn(1)
                )
                .Margin(0, 0, 0, 8)
                .GridRow(0),

                new ShinyFlexLayout([
                    new ShinyTextEntry().Placeholder("From YYYY-MM-DD").Text(histFromText).OnTextChanged((_, e) => { setHistFromText(e.NewTextValue ?? string.Empty); setHistoryPage(1); }).WidthRequest(132).HeightRequest(40),
                    new ShinyTextEntry().Placeholder("To YYYY-MM-DD").Text(histToText).OnTextChanged((_, e) => { setHistToText(e.NewTextValue ?? string.Empty); setHistoryPage(1); }).WidthRequest(132).HeightRequest(40),
                    UiHelpers.Chip("All Locations", histLocFilter is null, () => { setHistLocFilter(null); setHistoryPage(1); }),
                    ..history.Select(h => h.Location).Distinct().OrderBy(n => n).Select(loc => UiHelpers.Chip(loc, histLocFilter == loc, () => { setHistLocFilter(loc); setHistoryPage(1); })),
                    UiHelpers.Chip("All Reasons", !histReasonFilter.HasValue, () => { setHistReasonFilter(null); setHistoryPage(1); }),
                    ..WasteReasons.Select(r => UiHelpers.Chip(ReasonLabel(r), histReasonFilter == r, () => { setHistReasonFilter(r); setHistoryPage(1); }))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4).Margin(0, 0, 0, 8).GridRow(1),

                Grid("Auto", canViewCost ? "*,*" : "*",
                    UiHelpers.KpiTile("Records", $"{filteredHist.Count}", "Write-offs", BrandTheme.Primary, _tier == LayoutTier.Phone).GridColumn(0),
                    canViewCost
                        ? UiHelpers.KpiTile("Value Impact", UiHelpers.Money(totalHistLoss, currency), "Stock loss total", BrandTheme.Danger, _tier == LayoutTier.Phone).GridColumn(1)
                        : null
                ).ColumnSpacing(8)
                .Margin(0, 0, 0, 8)
                .GridRow(2),

                new ShinyDataGrid<StockAdjustmentHistory>()
                    .ItemsSource(pageSlice)
                    .Columns($"waste:hist:{_tier}:{canViewCost}:{BrandTheme.IsDark}:{currency}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "#", Width = new GridLength(0.65, GridUnitType.Star), ValueGetter = x => $"#{((StockAdjustmentHistory)x).Id}" },
                            new() { Title = "Date", Width = new GridLength(0.95, GridUnitType.Star), ValueGetter = x => ((StockAdjustmentHistory)x).Date.ToString("yyyy-MM-dd") },
                            new() { Title = "Location", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((StockAdjustmentHistory)x).Location },
                            new() { Title = "Reason", Width = new GridLength(1.15, GridUnitType.Star), ValueGetter = x => ReasonLabel(((StockAdjustmentHistory)x).Reason) },
                            new() { Title = "Items", Width = new GridLength(0.65, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockAdjustmentHistory)x).ItemCount }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Loss",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockAdjustmentHistory)x).Value,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                                CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.DangerSoftFg, FontAttributes = FontAttributes.Bold }
                            });
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loadingHist)
                    .EmptyText("No damage or waste recorded yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) _ = LoadDetailAsync(row.Id);
                    })
                    .GridRow(3),
                totalHistPages > 1
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safeHistPage > 1).OnClicked(() => setHistoryPage(safeHistPage - 1)).GridColumn(0),
                        Label($"Page {safeHistPage} of {totalHistPages}").TextColor(BrandTheme.TextMuted).FontSize(11).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safeHistPage < totalHistPages).OnClicked(() => setHistoryPage(safeHistPage + 1)).GridColumn(2)
                    ).Margin(0, 8, 0, 0).GridRow(4)
                    : BoxView().HeightRequest(0).GridRow(4)
            )
            .WithKey("waste:history:list");
        }

        return Grid("Auto,Auto,*", "*",
            new ButtonGroup(
            [
                new ShinyButton().Text("Record Write-Off").HeightRequest(38).FontSize(12),
                new ShinyButton().Text("Recent Write-Offs").HeightRequest(38).FontSize(12)
            ])
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(tab == "history" ? 1 : 0)
            .SelectedAppearance(ButtonAppearance.Filled)
            .UnselectedAppearance(ButtonAppearance.Outlined)
            .CornerRadius(10)
            .HFill()
            .OnSelectionChanged((_, e) => setTab(e.SelectedIndex == 1 ? "history" : "record"))
            .GridRow(0),

            error is not null
                ? UiHelpers.ErrorBanner(error).Margin(0, 8, 0, 0).GridRow(1)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

            Grid("*", "*",
                (tab == "history" ? RenderHistoryTab() : RenderRecordTab())
                    .WithKey($"waste:{tab}")
            )
            .Margin(0, 10, 0, 0)
            .GridRow(2)
        )
        .Padding(pad);
    }
}
