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
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class StockTransferView : HookComponent
{
    [Inject] IReceivingClient _receivingClient;
    [Inject] SessionController _session;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private sealed record TransferDraftLine(ItemRow Product, string QuantityText);

    private LayoutTier _tier = LayoutTier.Desktop;
    private ReceivingOptions? _options;

    public StockTransferView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public StockTransferView Options(ReceivingOptions? options)
    {
        _options = options;
        return this;
    }

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : 0m;

    public override VisualNode Render()
    {

        var (loadedOptions, setLoadedOptions) = UseState<ReceivingOptions?>(_options);
        var locations = (_options ?? loadedOptions)?.Locations ?? [];
        var (fromLocationId, setFromLocationId) = UseState<int?>(locations.FirstOrDefault()?.Id);
        var (toLocationId, setToLocationId) = UseState<int?>(locations.Skip(1).FirstOrDefault()?.Id ?? locations.FirstOrDefault()?.Id);

        var (searchResults, setSearchResults) = UseState<IReadOnlyList<ItemRow>>([]);
        var (searching, setSearching) = UseState(false);
        var (lines, setLines) = UseState<List<TransferDraftLine>>([]);
        var (notes, setNotes) = UseState(string.Empty);
        var (phonePane, setPhonePane) = UseState("search");
        var (submitting, setSubmitting) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (subView, setSubView) = UseState("new");
        var (historyPage, setHistoryPage) = UseState<PagedResult<TransferRow>?>(null);
        var (historyPageNum, setHistoryPageNum) = UseState(1);
        var (loadingHistory, setLoadingHistory) = UseState(false);
        var (editingTransferId, setEditingTransferId) = UseState<int?>(null);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var queryRef = UseRef(string.Empty);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var historyCtsRef = UseRef<CancellationTokenSource?>(null);
        var (searchFocused, setSearchFocused) = UseState(false);
        var blurCtsRef = UseRef<CancellationTokenSource?>(null);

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

        var effectiveFromId = fromLocationId ?? locations.FirstOrDefault()?.Id;
        var effectiveToId = toLocationId ?? locations.Skip(1).FirstOrDefault()?.Id ?? locations.FirstOrDefault()?.Id;
        var sameLocation = effectiveFromId.HasValue && effectiveToId.HasValue && effectiveFromId.Value == effectiveToId.Value;

        async Task LoadHistoryAsync(int pageNum)
        {
            var cts = RequestCancellation.Replace(historyCtsRef, out var ct);

            setLoadingHistory(true);
            setError(null);
            try
            {
                var res = await _receivingClient.TransferHistoryAsync(page: pageNum, pageSize: 30, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    setHistoryPageNum(pageNum);
                    setHistoryPage(res);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    setError($"Unable to load transfer history. {ex.Message}");
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    setLoadingHistory(false);
                }
                RequestCancellation.ReleaseOwned(historyCtsRef, cts);
            }
        }

        async Task LoadSourceItemsAsync(int locId, string query, CancellationToken ct)
        {
            setSearching(true);
            try
            {
                var found = await _receivingClient.SearchAsync(query.Trim(), CancellationToken.None, locationId: locId, receivableOnly: false);
                if (!ct.IsCancellationRequested)
                {
                    setSearchResults(found);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    setError(ex.Message);
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    setSearching(false);
                }
            }
        }

        async Task DebouncedSearchAsync(int locId, string query)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await LoadSourceItemsAsync(locId, query, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        async Task LoadOptionsIfNeededAsync()
        {
            if (_options is not null) return;
            try
            {
                var opts = await _receivingClient.OptionsAsync();
                setLoadedOptions(opts);
                if (!fromLocationId.HasValue && opts.Locations.Count > 0)
                {
                    setFromLocationId(opts.Locations[0].Id);
                }
                if (!toLocationId.HasValue && opts.Locations.Count > 0)
                {
                    setToLocationId(opts.Locations.Skip(1).FirstOrDefault()?.Id ?? opts.Locations[0].Id);
                }
            }
            catch { }
        }

        UseEffect(() =>
        {
            _ = LoadOptionsIfNeededAsync();
            return () =>
            {
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(historyCtsRef);
                RequestCancellation.CancelSlot(blurCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (subView == "history")
            {
                _ = LoadHistoryAsync(historyPageNum);
            }
        }, [subView]);

        UseEffect(() =>
        {
            if (!effectiveFromId.HasValue) return;
            _ = DebouncedSearchAsync(effectiveFromId.Value, queryRef.Current);
        }, [effectiveFromId ?? 0]);

        void AddLine(ItemRow item)
        {
            setError(null);
            var next = new List<TransferDraftLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == item.Id);
            if (idx >= 0)
            {
                var curQty = ParseDecimal(next[idx].QuantityText);
                next[idx] = next[idx] with { QuantityText = (curQty + 1m).ToString("0.##", CultureInfo.InvariantCulture) };
            }
            else
            {
                next.Add(new TransferDraftLine(item, "1"));
            }
            setLines(next);
            _essentials.HapticClick();
        }

        void UpdateLineQty(int productId, string qtyText)
        {
            setLines(lines.Select(l => l.Product.Id == productId ? l with { QuantityText = qtyText } : l).ToList());
        }

        void StepLineQty(int productId, decimal delta)
        {
            var next = new List<TransferDraftLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == productId);
            if (idx < 0) return;
            var cur = ParseDecimal(next[idx].QuantityText);
            var updated = cur + delta;
            if (updated <= 0m)
            {
                next.RemoveAt(idx);
            }
            else
            {
                next[idx] = next[idx] with { QuantityText = updated.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            setLines(next);
        }

        void RemoveLine(int productId)
        {
            setLines(lines.Where(l => l.Product.Id != productId).ToList());
        }

        var hasOverstockError = lines.Any(l => ParseDecimal(l.QuantityText) > l.Product.Stock);
        var hasInvalidQty = lines.Any(l => ParseDecimal(l.QuantityText) <= 0m);
        var canSubmit = !submitting && !sameLocation && !hasOverstockError && !hasInvalidQty && lines.Count > 0 && effectiveFromId.HasValue && effectiveToId.HasValue;

        async Task ConfirmTransferAsync()
        {
            if (!canSubmit || !effectiveFromId.HasValue || !effectiveToId.HasValue) return;

            var fromName = locations.FirstOrDefault(l => l.Id == effectiveFromId.Value)?.Name ?? "Source";
            var toName = locations.FirstOrDefault(l => l.Id == effectiveToId.Value)?.Name ?? "Destination";

            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Confirm Stock Transfer",
                    $"Transfer {lines.Count} line(s) from {fromName} to {toName}?",
                    "Transfer",
                    "Cancel");
                if (!ok) return;
            }

            setSubmitting(true);
            setError(null);
            try
            {
                var cmd = new TransferCommand(
                    RequestId: Guid.NewGuid(),
                    SourceLocationId: effectiveFromId.Value,
                    DestinationLocationId: effectiveToId.Value,
                    Lines: lines.Select(l => new TransferLine(l.Product.Id, ParseDecimal(l.QuantityText))).ToList(),
                    Notes: notes.Trim())
                {
                    WorkingDate = (_options ?? loadedOptions)?.WorkingDate
                };

                var result = await _receivingClient.TransferAsync(cmd);
                CacheInvalidator.InvalidateStock(_cache);
                _essentials.HapticLongPress();
                setLines([]);
                setNotes(string.Empty);
                _ = DebouncedSearchAsync(effectiveFromId.Value, queryRef.Current);
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync($"Transfer #{result.Id} completed ({result.ItemCount} items)");
                }
            }
            catch (Exception ex)
            {
                setError($"Transfer failed. {ex.Message}");
            }
            finally
            {
                setSubmitting(false);
            }
        }

        VisualNode RenderSearchPane() =>
            Grid("Auto,Auto,Auto,*", "*",
                VStack(6,
                    Label("From Location")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold),
                    HScrollView(
                        HStack(6,
                            locations.Select(loc =>
                                UiHelpers.Chip(loc.Name, effectiveFromId == loc.Id, () =>
                                {
                                    setFromLocationId(loc.Id);
                                    setLines([]);
                                }))
                        )
                    )
                )
                .GridRow(0),

                VStack(6,
                    Label("To Location")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold),
                    HScrollView(
                        HStack(6,
                            locations.Select(loc =>
                                UiHelpers.Chip(loc.Name, effectiveToId == loc.Id, () => setToLocationId(loc.Id)))
                        )
                    ),
                    sameLocation
                        ? Border(
                            Label("Select two different locations to transfer stock.")
                                .TextColor(BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .Padding(10, 6)
                        )
                        .BackgroundColor(BrandTheme.WarningSoft)
                        .Stroke(BrandTheme.WarningSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        : null
                )
                .GridRow(1),

                new ShinyTextEntry()
                    .Placeholder("Search source stock by name or barcode…")
                    .Text(queryRef.Current)
                    .OnFocused(HandleSearchFocus)
                    .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                    .OnTextChanged((_, e) =>
                    {
                        var q = e.NewTextValue ?? string.Empty;
                        var changed = q != queryRef.Current;
                        queryRef.Current = q;
                        if (changed && !string.IsNullOrEmpty(q))
                        {
                            HandleSearchFocus();
                        }
                        if (effectiveFromId.HasValue)
                        {
                            _ = DebouncedSearchAsync(effectiveFromId.Value, q);
                        }
                    })
                    .HeightRequest(44)
                    .GridRow(2),

                (searchFocused
                    ? (VisualNode)new ShinyVirtualizedGrid<ItemRow>()
                        .ItemsSource(searchResults)
                        .ColumnCount(1)
                        .ItemSpacing(8)
                        .CellPadding(new Thickness(0))
                        .EmptyText(searching ? "Loading source stock…" : "No matching stock items")
                        .RenderItem(item =>
                        {
                            var meta = string.IsNullOrWhiteSpace(item.Barcode) ? item.Unit : $"{item.Barcode} · {item.Unit}";
                            var oos = item.Stock <= 0m;
                            return Border(
                                Grid("Auto", "*,Auto",
                                    VStack(2,
                                        Label(item.Name)
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        Label(meta)
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                    )
                                    .VCenter()
                                    .GridColumn(0),
                                    VStack(3,
                                        Border(
                                            Label($"{item.Stock:0.##} avail")
                                                .TextColor(oos ? BrandTheme.DangerSoftFg : BrandTheme.SuccessSoftFg)
                                                .FontSize(10)
                                                .FontAttributes(FontAttributes.Bold)
                                        )
                                        .Padding(7, 2)
                                        .BackgroundColor(oos ? BrandTheme.DangerSoft : BrandTheme.SuccessSoft)
                                        .Stroke(oos ? BrandTheme.DangerSoftBorder : BrandTheme.SuccessSoftBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(99))
                                        .VCenter(),
                                        Label("+ Add")
                                            .TextColor(BrandTheme.PrimaryText)
                                            .FontSize(11)
                                            .FontAttributes(FontAttributes.Bold)
                                            .HorizontalTextAlignment(TextAlignment.End)
                                    )
                                    .VCenter()
                                    .HEnd()
                                    .GridColumn(1)
                                )
                                .ColumnSpacing(10)
                                .Padding(12, 9)
                            )
                            .BackgroundColor(BrandTheme.CardSurface)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                        })
                        .OnItemSelected(AddLine)
                    : Border(
                        Label("Focus search box to find & add items")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .HorizontalTextAlignment(TextAlignment.Center)
                            .Padding(12, 14)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    .VStart())
                    .GridRow(3)
            )
            .RowSpacing(10);

        VisualNode RenderLinesPane() =>
            ScrollView(
                VStack(12,
                    UiHelpers.Card(
                        VStack(12,
                            Grid("Auto", "*,Auto",
                                Label($"Transfer Lines ({lines.Count})")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(15)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                lines.Count > 0
                                    ? Label("Clear")
                                        .TextColor(BrandTheme.Danger)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .OnTapped(() => setLines([]))
                                        .GridColumn(1)
                                    : null
                            ),

                            error is not null ? UiHelpers.ErrorBanner(error) : null,

                            lines.Count == 0
                                ? UiHelpers.EmptyState("No transfer items", "Tap products from source stock to add them.")
                                : VStack(8,
                                    lines.Select(line =>
                                    {
                                        var qty = ParseDecimal(line.QuantityText);
                                        var over = qty > line.Product.Stock;
                                        return Border(
                                            VStack(8,
                                                Grid("Auto", "*,Auto",
                                                    VStack(1,
                                                        Label(line.Product.Name)
                                                            .TextColor(BrandTheme.TextPrimary)
                                                            .FontSize(13)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                                        Label($"Available: {line.Product.Stock:0.##} {line.Product.Unit}")
                                                            .TextColor(over ? BrandTheme.DangerSoftFg : BrandTheme.TextMuted)
                                                            .FontSize(11)
                                                    )
                                                    .GridColumn(0),

                                                    Label("Remove")
                                                        .TextColor(BrandTheme.Danger)
                                                        .FontSize(11)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .OnTapped(() => RemoveLine(line.Product.Id))
                                                        .GridColumn(1)
                                                ),
                                                HStack(8,
                                                    StepperBtn("−", () => StepLineQty(line.Product.Id, -1)),
                                                    new ShinyTextEntry()
                                                        .Placeholder("Qty")
                                                        .Text(line.QuantityText)
                                                        .OnTextChanged((_, e) => UpdateLineQty(line.Product.Id, e.NewTextValue ?? string.Empty))
                                                        .WidthRequest(84)
                                                        .HeightRequest(36),
                                                    StepperBtn("+", () => StepLineQty(line.Product.Id, 1)),
                                                    over
                                                        ? new PillView()
                                                            .Text("Exceeds Available")
                                                            .Type(PillType.Critical)
                                                            .FontSize(10)
                                                            .VCenter()
                                                        : null
                                                )
                                            )
                                            .Padding(10)
                                        )
                                        .BackgroundColor(over ? BrandTheme.DangerSoft : BrandTheme.CardElevated)
                                        .Stroke(over ? BrandTheme.DangerSoftBorder : BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                    })
                                ),

                            new ShinyTextEntry()
                                .Placeholder("Transfer notes (optional)…")
                                .Text(notes)
                                .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                                .HeightRequest(42),

                            new ShinyButton()
                                .Text(submitting ? "Transferring…" : "Confirm Transfer")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(submitting)
                                .IsEnabled(canSubmit)
                                .HeightRequest(46)
                                .HFill()
                                .OnClicked(ConfirmTransferAsync)
                        ),
                        padding: 16)
                )
            );

        VisualNode RenderHistory()
        {
            var compact = _tier == LayoutTier.Phone;
            var totalPages = historyPage is null ? 1 : Math.Max(1, (int)Math.Ceiling(historyPage.Pagination.Total / (double)Math.Max(1, historyPage.Pagination.Size)));

            IReadOnlyList<DataGridColumn> BuildCols()
            {
                var cols = new List<DataGridColumn>
                {
                    new()
                    {
                        Title = "Date",
                        PropertyName = nameof(TransferRow.At),
                        Width = new GridLength(1.05, GridUnitType.Star),
                        ValueGetter = x => ((TransferRow)x).At,
                        TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, HH:mm") : "—"
                    },
                    new()
                    {
                        Title = "Product",
                        PropertyName = nameof(TransferRow.Product),
                        Width = new GridLength(1.5, GridUnitType.Star),
                        ValueGetter = x => ((TransferRow)x).Product
                    },
                    new()
                    {
                        Title = "Route",
                        PropertyName = nameof(TransferRow.Source),
                        Width = new GridLength(1.5, GridUnitType.Star),
                        ValueGetter = x => $"{((TransferRow)x).Source} → {((TransferRow)x).Destination}"
                    },
                    new()
                    {
                        Title = "Qty",
                        PropertyName = nameof(TransferRow.Quantity),
                        Width = new GridLength(0.75, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((TransferRow)x).Quantity,
                        TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                    }
                };
                if (!compact)
                {
                    cols.Add(new()
                    {
                        Title = "Notes",
                        PropertyName = nameof(TransferRow.Notes),
                        Width = new GridLength(1.4, GridUnitType.Star),
                        NullText = "—",
                        ValueGetter = x => string.IsNullOrWhiteSpace(((TransferRow)x).Notes) ? null : ((TransferRow)x).Notes
                    });
                }
                return cols;
            }

            return Grid("Auto,Auto,*,Auto", "*",
                Grid("Auto", "*,Auto",
                    Label("Transfer History")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    new ShinyButton()
                        .Text(loadingHistory ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loadingHistory)
                        .HeightRequest(34)
                        .OnClicked(() => LoadHistoryAsync(historyPageNum))
                        .GridColumn(1)
                ).GridRow(0),

                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                new ShinyDataGrid<TransferRow>()
                    .ItemsSource(historyPage?.Items ?? [])
                    .Columns($"transfer:history:{_tier}:{BrandTheme.IsDark}", BuildCols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loadingHistory)
                    .EmptyText("No stock transfers recorded yet")
                    .GridRow(2),

                historyPage is not null
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton()
                            .Text("Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(historyPageNum > 1)
                            .HeightRequest(34)
                            .OnClicked(() => LoadHistoryAsync(Math.Max(1, historyPageNum - 1)))
                            .GridColumn(0),
                        Label($"Page {historyPageNum} of {totalPages} · {historyPage.Pagination.Total} rows")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .HCenter()
                            .VCenter()
                            .GridColumn(1),
                        new ShinyButton()
                            .Text("Next")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(historyPageNum < totalPages)
                            .HeightRequest(34)
                            .OnClicked(() => LoadHistoryAsync(Math.Min(totalPages, historyPageNum + 1)))
                            .GridColumn(2)
                    ).GridRow(3)
                    : null
            ).RowSpacing(10);
        }

        VisualNode RenderBody()
        {
            if (subView == "history")
            {
                return RenderHistory();
            }

            if (_tier != LayoutTier.Phone)
            {
                return Grid("*", "*,*",
                    RenderSearchPane().GridColumn(0),
                    RenderLinesPane().GridColumn(1)
                )
                .ColumnSpacing(16);
            }

            return Grid("Auto,*", "*",
                new ButtonGroup(
                [
                    new ShinyButton().Text("Source Stock").HeightRequest(34),
                    new ShinyButton().Text($"Transfer ({lines.Count})").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(phonePane == "lines" ? 1 : 0)
                .OnSelectionChanged((_, e) => setPhonePane(e.SelectedIndex == 1 ? "lines" : "search"))
                .GridRow(0),

                (phonePane == "lines" ? RenderLinesPane() : RenderSearchPane())
                    .GridRow(1)
            )
            .RowSpacing(10);
        }

        if (editingTransferId.HasValue)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("stock-transfer")
                    .RecordId(editingTransferId.Value)
                    .Tier(_tier)
                    .OnClose(() => setEditingTransferId(null))
                    .OnChanged(_result => _ = LoadHistoryAsync(historyPageNum))
            ).WithKey($"transfer:admin-edit:{editingTransferId.Value}");
        }

        return Grid("Auto,*", "*",
            Grid("Auto", "*,Auto",
                new ButtonGroup(
                [
                    new ShinyButton().Text("New Transfer").HeightRequest(34),
                    new ShinyButton().Text("Transfer History").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(subView == "history" ? 1 : 0)
                .OnSelectionChanged((_, e) => setSubView(e.SelectedIndex == 1 ? "history" : "new"))
                .HStart()
                .GridColumn(0),
                canManageUsers && subView == "history" && historyPage?.Items.FirstOrDefault() is { } latestXfer
                    ? new ShinyButton()
                        .Text("Edit / Void Record")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .OnClicked(() => setEditingTransferId(latestXfer.Id))
                        .GridColumn(1)
                    : null
            )
            .GridRow(0),

            RenderBody().GridRow(1)
        )
        .RowSpacing(10);
    }

    private static VisualNode StepperBtn(string text, Action onTap) =>
        Border(
            Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(15)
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
