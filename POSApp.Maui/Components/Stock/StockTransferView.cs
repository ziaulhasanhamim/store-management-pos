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
using NativeBorder = Microsoft.Maui.Controls.Border;
using NativeGrid = Microsoft.Maui.Controls.Grid;
using NativeLabel = Microsoft.Maui.Controls.Label;
using NativeRoundRectangle = Microsoft.Maui.Controls.Shapes.RoundRectangle;
using NativeVStack = Microsoft.Maui.Controls.VerticalStackLayout;
using NativeView = Microsoft.Maui.Controls.View;
using NativeColDef = Microsoft.Maui.Controls.ColumnDefinition;
using NativeLayoutOptions = Microsoft.Maui.Controls.LayoutOptions;

namespace POSApp.Maui.Components;

public sealed class StockTransferView : HookComponent
{
    private sealed record TransferDraftLine(ItemRow Product, string QuantityText);

    private sealed class SourceCellRefs
    {
        public required NativeBorder Root;
        public required NativeLabel NameLabel;
        public required NativeLabel MetaLabel;
        public required NativeBorder StockPill;
        public required NativeLabel StockLabel;
        public required NativeLabel AddLabel;
    }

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
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var locations = _options?.Locations ?? [];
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

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var historyCtsRef = UseRef<CancellationTokenSource?>(null);

        var effectiveFromId = fromLocationId ?? locations.FirstOrDefault()?.Id;
        var effectiveToId = toLocationId ?? locations.Skip(1).FirstOrDefault()?.Id ?? locations.FirstOrDefault()?.Id;
        var sameLocation = effectiveFromId.HasValue && effectiveToId.HasValue && effectiveFromId.Value == effectiveToId.Value;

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

        void CancelHistory()
        {
            var prev = historyCtsRef.Current;
            historyCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadHistoryAsync(int pageNum)
        {
            CancelHistory();
            var cts = new CancellationTokenSource();
            historyCtsRef.Current = cts;
            var ct = cts.Token;

            SafeSet(() =>
            {
                setLoadingHistory(true);
                setError(null);
            });
            try
            {
                var res = await receivingClient.TransferHistoryAsync(page: pageNum, pageSize: 30, ct: ct);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() =>
                    {
                        setHistoryPageNum(pageNum);
                        setHistoryPage(res);
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load transfer history. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoadingHistory(false));
                }
            }
        }

        async Task LoadSourceItemsAsync(int locId, string query, CancellationToken ct)
        {
            SafeSet(() => setSearching(true));
            try
            {
                var found = await receivingClient.SearchAsync(query.Trim(), ct, locationId: locId, receivableOnly: false);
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

        async Task DebouncedSearchAsync(int locId, string query)
        {
            CancelSearch();
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            try
            {
                await Task.Delay(220, cts.Token);
                await LoadSourceItemsAsync(locId, query, cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                CancelSearch();
                CancelHistory();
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
            essentials.HapticClick();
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

            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Confirm Stock Transfer",
                    $"Transfer {lines.Count} line(s) from {fromName} to {toName}?",
                    "Transfer",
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
                var cmd = new TransferCommand(
                    RequestId: Guid.NewGuid(),
                    SourceLocationId: effectiveFromId.Value,
                    DestinationLocationId: effectiveToId.Value,
                    Lines: lines.Select(l => new TransferLine(l.Product.Id, ParseDecimal(l.QuantityText))).ToList(),
                    Notes: notes.Trim())
                {
                    WorkingDate = _options?.WorkingDate
                };

                var result = await receivingClient.TransferAsync(cmd);
                essentials.HapticLongPress();
                SafeSet(() =>
                {
                    setLines([]);
                    setNotes(string.Empty);
                });
                _ = DebouncedSearchAsync(effectiveFromId.Value, queryRef.Current);
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Transfer #{result.Id} completed ({result.ItemCount} items)");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Transfer failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setSubmitting(false));
            }
        }

        NativeView CreateSourceCell()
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
            var stockLabel = new NativeLabel
            {
                FontSize = 10,
                FontAttributes = FontAttributes.Bold
            };
            var stockPill = new NativeBorder
            {
                Padding = new Thickness(7, 2),
                StrokeThickness = 1,
                StrokeShape = new NativeRoundRectangle { CornerRadius = new CornerRadius(99) },
                VerticalOptions = NativeLayoutOptions.Center,
                Content = stockLabel
            };
            var addLabel = new NativeLabel
            {
                Text = "+ Add",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End
            };

            var left = new NativeVStack { Spacing = 2, VerticalOptions = NativeLayoutOptions.Center, Children = { nameLabel, metaLabel } };
            var right = new NativeVStack { Spacing = 3, VerticalOptions = NativeLayoutOptions.Center, HorizontalOptions = NativeLayoutOptions.End, Children = { stockPill, addLabel } };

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

            root.Resources["refs"] = new SourceCellRefs
            {
                Root = root,
                NameLabel = nameLabel,
                MetaLabel = metaLabel,
                StockPill = stockPill,
                StockLabel = stockLabel,
                AddLabel = addLabel
            };
            return root;
        }

        void BindSourceCell(NativeView view, ItemRow item)
        {
            if (view is not NativeBorder border
                || !border.Resources.TryGetValue("refs", out var obj)
                || obj is not SourceCellRefs r)
            {
                return;
            }

            r.Root.BackgroundColor = BrandTheme.CardSurface;
            r.Root.Stroke = BrandTheme.CardBorder;
            r.NameLabel.Text = item.Name;
            r.NameLabel.TextColor = BrandTheme.TextPrimary;
            r.MetaLabel.Text = string.IsNullOrWhiteSpace(item.Barcode) ? item.Unit : $"{item.Barcode} · {item.Unit}";
            r.MetaLabel.TextColor = BrandTheme.TextMuted;
            r.StockLabel.Text = $"{item.Stock:0.##} avail";
            if (item.Stock <= 0m)
            {
                r.StockPill.BackgroundColor = BrandTheme.DangerSoft;
                r.StockPill.Stroke = BrandTheme.DangerSoftBorder;
                r.StockLabel.TextColor = BrandTheme.DangerSoftFg;
            }
            else
            {
                r.StockPill.BackgroundColor = BrandTheme.SuccessSoft;
                r.StockPill.Stroke = BrandTheme.SuccessSoftBorder;
                r.StockLabel.TextColor = BrandTheme.SuccessSoftFg;
            }
            r.AddLabel.TextColor = BrandTheme.PrimaryText;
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

                new TextEntry()
                    .Placeholder("Search source stock by name or barcode…")
                    .Text(queryRef.Current)
                    .OnTextChanged((_, e) =>
                    {
                        queryRef.Current = e.NewTextValue ?? string.Empty;
                        if (effectiveFromId.HasValue)
                        {
                            _ = DebouncedSearchAsync(effectiveFromId.Value, queryRef.Current);
                        }
                    })
                    .HeightRequest(44)
                    .GridRow(2),

                new ShinyVirtualizedGrid<ItemRow>()
                    .ItemsSource(searchResults)
                    .ColumnCount(1)
                    .ItemSpacing(8)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Loading source stock…" : "No matching stock items")
                    .ItemCell(CreateSourceCell, BindSourceCell)
                    .OnItemSelected(AddLine)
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
                                                    new TextEntry()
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

                            new TextEntry()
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
                    .FilterMode(DataGridFilterMode.Toolbar)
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

        return Grid("Auto,*", "*",
            new ButtonGroup(
            [
                new ShinyButton().Text("New Transfer").HeightRequest(34),
                new ShinyButton().Text("Transfer History").HeightRequest(34)
            ])
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(subView == "history" ? 1 : 0)
            .OnSelectionChanged((_, e) => setSubView(e.SelectedIndex == 1 ? "history" : "new"))
            .HStart()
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
