using System.Globalization;
using System.Text.Json;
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
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using DataGridSummaryScope = Shiny.Maui.Controls.DataGrid.DataGridSummaryScope;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class StockTakeView : HookComponent
{
    private static readonly JsonSerializerOptions DraftJsonOptions = new(JsonSerializerDefaults.Web);

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockTakeView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static decimal? ParseNullableDecimal(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : null;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var stockTakeClient = Component.Services.GetRequiredService<IStockTakeClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var draftClient = Component.Services.GetRequiredService<IDraftClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var pad = _tier == LayoutTier.Phone ? 14 : 20;

        // Directory state
        var (history, setHistory) = UseState<IReadOnlyList<StockTakeRow>>([]);
        var (loadingHistory, setLoadingHistory) = UseState(false);
        var (showStartPicker, setShowStartPicker) = UseState(false);
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (starting, setStarting) = UseState(false);

        // Active count state
        var (activeTakeId, setActiveTakeId) = UseState<int?>(null);
        var (activePage, setActivePage) = UseState<StockTakePage?>(null);
        var (listData, setListData) = UseState<StockTakeList?>(null);
        var (loadingActive, setLoadingActive) = UseState(false);
        var (busyAction, setBusyAction) = UseState(false);

        var (blindMode, setBlindMode) = UseState(false);
        var (inputMode, setInputMode) = UseState("scan"); // "scan" | "type"
        var (statusFilter, setStatusFilter) = UseState("all"); // "all" | "uncounted" | "counted" | "differences" | "matched"
        var (categoryFilterId, setCategoryFilterId) = UseState<int?>(null);
        var (browsePage, setBrowsePage) = UseState(1);
        var (reviewMode, setReviewMode) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);

        const int browsePageSize = 50;

        var (selectedProductId, setSelectedProductId) = UseState<int?>(null);
        var (padQtyText, setPadQtyText) = UseState(string.Empty);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadHistoryAsync()
        {
            SafeSet(() =>
            {
                setLoadingHistory(true);
                setError(null);
            });
            try
            {
                var paged = await stockTakeClient.HistoryAsync(1, 50);
                SafeSet(() => setHistory(paged.Items));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load stock takes. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setLoadingHistory(false));
            }
        }

        async Task LoadLocationsAsync()
        {
            try
            {
                var opts = await receivingClient.OptionsAsync();
                SafeSet(() => setLocations(opts.Locations));
            }
            catch { }
        }

        async Task BrowseAsync(int takeId, string? q, string status, int? catId, int targetPage, CancellationToken ct)
        {
            try
            {
                var res = await stockTakeClient.BrowseAsync(takeId, q, status == "all" ? "" : status, catId, "name", targetPage, browsePageSize, CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() =>
                    {
                        setBrowsePage(targetPage);
                        setListData(res);
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
        }

        async Task OpenTakeAsync(int takeId)
        {
            SafeSet(() =>
            {
                setActiveTakeId(takeId);
                setLoadingActive(true);
                setSelectedProductId(null);
                setPadQtyText(string.Empty);
                setCategoryFilterId(null);
                setBrowsePage(1);
                setReviewMode(false);
                setError(null);
            });
            try
            {
                var pg = await stockTakeClient.ReadAsync(takeId);
                var list = await stockTakeClient.BrowseAsync(takeId, searchText, statusFilter == "all" ? "" : statusFilter, null, "name", 1, browsePageSize);
                SafeSet(() =>
                {
                    setActivePage(pg);
                    setListData(list);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to open stock take #{takeId}. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setLoadingActive(false));
            }
        }

        async Task StartNewTakeAsync(int locationId)
        {
            if (starting) return;
            SafeSet(() =>
            {
                setStarting(true);
                setError(null);
            });
            try
            {
                var newId = await stockTakeClient.StartAsync(new StockTakeStartInput { LocationId = locationId });
                SafeSet(() => setShowStartPicker(false));
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Started stock take #{newId}");
                await OpenTakeAsync(newId);
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to start stock take. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setStarting(false));
            }
        }

        async Task DebouncedBrowseAsync(int takeId, string q, string status, int? catId = null, int targetPage = 1)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(200, ct)) return;
                await BrowseAsync(takeId, q, status, catId ?? categoryFilterId, targetPage, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        async Task SaveCountAsync(int productId, decimal? qty, string toastLabel)
        {
            if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || busyAction) return;
            SafeSet(() =>
            {
                setBusyAction(true);
                setError(null);
            });
            try
            {
                var snapshotItem = listData?.Rows.FirstOrDefault(r => r.Item.ProductId == productId)?.Item
                    ?? activePage.Items.FirstOrDefault(i => i.ProductId == productId);
                var count = new StockTakeCount(productId, qty) { Snapshot = snapshotItem };
                var updated = await stockTakeClient.SaveAsync(
                    activeTakeId.Value,
                    new StockTakeSave(activePage.Revision, activePage.Reason, [count]));

                SafeSet(() =>
                {
                    setActivePage(updated);
                    setPadQtyText(qty.HasValue ? qty.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
                });
                await BrowseAsync(activeTakeId.Value, searchText, statusFilter, categoryFilterId, browsePage, CancellationToken.None);

                // Best-effort draft sync
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var payload = JsonSerializer.Serialize(new { Revision = updated.Revision, ProductId = productId, Quantity = qty }, DraftJsonOptions);
                        await draftClient.SaveAsync($"stock-take:{activeTakeId.Value}", new EditorDraftInput(updated.Revision, payload, Guid.NewGuid()));
                    }
                    catch { }
                });

                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync(toastLabel);
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Save failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusyAction(false));
            }
        }

        async Task HandleScanPlusOneAsync()
        {
            if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit) return;
            var code = searchText.Trim();
            if (string.IsNullOrEmpty(code)) return;

            try
            {
                var match = listData?.Rows.Select(r => r.Item).FirstOrDefault(i =>
                    string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase))
                    ?? activePage.Items.FirstOrDefault(i =>
                        string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase));

                if (match is null)
                {
                    var searched = await stockTakeClient.SearchAsync(activeTakeId.Value, code);
                    match = searched.FirstOrDefault(i =>
                        string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase));
                }

                if (match is null)
                {
                    SafeSet(() => setError($"No item matched barcode '{code}'."));
                    return;
                }

                var nextQty = (match.Counted ?? 0m) + 1m;
                SafeSet(() =>
                {
                    setSelectedProductId(match.ProductId);
                    setSearchText(string.Empty);
                });
                await SaveCountAsync(match.ProductId, nextQty, $"{match.Name}: {nextQty:0.##}");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
        }

        async Task RefreshTakeAsync()
        {
            if (!activeTakeId.HasValue || activePage is null || busyAction) return;
            SafeSet(() =>
            {
                setBusyAction(true);
                setError(null);
            });
            try
            {
                var updated = await stockTakeClient.RefreshAsync(activeTakeId.Value, new StockTakeRefresh(activePage.Revision));
                SafeSet(() => setActivePage(updated));
                await BrowseAsync(activeTakeId.Value, searchText, statusFilter, categoryFilterId, browsePage, CancellationToken.None);
                if (toaster is not null) await toaster.InfoAsync("Expected quantities refreshed");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Refresh failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusyAction(false));
            }
        }

        async Task SaveAllAsync()
        {
            if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || busyAction) return;
            SafeSet(() =>
            {
                setBusyAction(true);
                setError(null);
            });
            try
            {
                var updated = await stockTakeClient.SaveAsync(
                    activeTakeId.Value,
                    new StockTakeSave(activePage.Revision, activePage.Reason, []));
                SafeSet(() => setActivePage(updated));

                try
                {
                    var payload = JsonSerializer.Serialize(new { updated.Revision, updated.Id }, DraftJsonOptions);
                    await draftClient.SaveAsync($"stock-take:{activeTakeId.Value}", new EditorDraftInput(updated.Revision, payload, Guid.NewGuid()));
                }
                catch { }

                if (toaster is not null) await toaster.SuccessAsync("Stock take draft saved");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Save failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusyAction(false));
            }
        }

        async Task DeleteDraftAsync()
        {
            if (!activeTakeId.HasValue || busyAction) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm("Delete unapplied stock take?", $"Delete draft stock take #{activeTakeId.Value}? All unapplied counts will be lost.", "Delete", "Keep");
                if (!ok) return;
            }
            SafeSet(() =>
            {
                setBusyAction(true);
                setError(null);
            });
            try
            {
                await stockTakeClient.DiscardDraftAsync(activeTakeId.Value);
                SafeSet(() =>
                {
                    setActiveTakeId(null);
                    setActivePage(null);
                    setListData(null);
                    setSelectedProductId(null);
                });
                await LoadHistoryAsync();
                if (toaster is not null) await toaster.InfoAsync("Draft stock take deleted");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Delete failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusyAction(false));
            }
        }

        async Task ApplyTakeAsync()
        {
            if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || busyAction) return;
            var counted = listData?.Counted ?? activePage.Items.Count(i => i.Counted.HasValue);
            var uncounted = listData?.Uncounted ?? activePage.Items.Count(i => !i.Counted.HasValue);
            var shortages = listData?.Shortages ?? activePage.Items.Count(i => (i.Difference ?? 0m) < 0m);
            var extras = listData?.Extras ?? activePage.Items.Count(i => (i.Difference ?? 0m) > 0m);
            var netVariance = activePage.Items.Sum(i => i.Value ?? 0m);

            if (dialogs is not null)
            {
                var msg = $"Counted: {counted} · Uncounted: {uncounted}\nShortages: {shortages} · Extras: {extras}\nNet Value Impact: {UiHelpers.Money(netVariance, currency)}\n\nApply adjustments to inventory?";
                var ok = await dialogs.Confirm("Review & Apply Stock Take", msg, "Apply Stock Take", "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setBusyAction(true);
                setError(null);
            });
            try
            {
                var applied = await stockTakeClient.ApplyAsync(
                    activeTakeId.Value,
                    new StockTakeApply(Guid.NewGuid(), activePage.Revision, Confirmed: true));
                essentials.HapticLongPress();
                SafeSet(() =>
                {
                    setActivePage(applied);
                    setReviewMode(false);
                });
                await BrowseAsync(activeTakeId.Value, searchText, statusFilter, categoryFilterId, browsePage, CancellationToken.None);
                if (toaster is not null) await toaster.SuccessAsync($"Stock take #{applied.Id} applied");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Apply failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusyAction(false));
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadHistoryAsync();
            _ = LoadLocationsAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        // DIRECTORY MODE
        if (!activeTakeId.HasValue)
        {
            IReadOnlyList<DataGridColumn> BuildDirectoryColumns() =>
            [
                new()
                {
                    Title = "Take #",
                    PropertyName = nameof(StockTakeRow.Id),
                    Width = new GridLength(0.8, GridUnitType.Star),
                    ValueGetter = x => $"#{((StockTakeRow)x).Id}"
                },
                new()
                {
                    Title = "Location",
                    PropertyName = nameof(StockTakeRow.Location),
                    Width = new GridLength(1.5, GridUnitType.Star),
                    ValueGetter = x => ((StockTakeRow)x).Location
                },
                new()
                {
                    Title = "Date",
                    PropertyName = nameof(StockTakeRow.Date),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    ValueGetter = x => ((StockTakeRow)x).Date.ToString("yyyy-MM-dd")
                },
                new()
                {
                    Title = "Progress",
                    PropertyName = "Progress",
                    Width = new GridLength(1.0, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x =>
                    {
                        var r = (StockTakeRow)x;
                        return $"{r.Counted}/{r.Items}";
                    }
                },
                new()
                {
                    Title = "Variance",
                    PropertyName = nameof(StockTakeRow.VarianceValue),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((StockTakeRow)x).VarianceValue,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                    CellStyle = x => x is StockTakeRow r
                        ? new DataGridCellStyle
                        {
                            TextColor = r.VarianceValue < 0m ? BrandTheme.Danger : r.VarianceValue > 0m ? BrandTheme.Success : BrandTheme.TextSecondary,
                            FontAttributes = r.VarianceValue != 0m ? FontAttributes.Bold : FontAttributes.None
                        }
                        : null
                },
                new()
                {
                    Title = "Status",
                    PropertyName = nameof(StockTakeRow.CompletedAt),
                    Width = new GridLength(0.9, GridUnitType.Star),
                    ValueGetter = x => ((StockTakeRow)x).CompletedAt.HasValue ? "APPLIED" : "DRAFT",
                    CellStyle = x => x is StockTakeRow r
                        ? new DataGridCellStyle
                        {
                            TextColor = r.CompletedAt.HasValue ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg,
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                }
            ];

            return Grid("Auto,Auto,Auto,*", "*",
                Grid("Auto", "*,Auto",
                    VStack(1,
                        Label("Stock Takes")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(17)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Select a count session or start a new physical count.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                    )
                    .VCenter()
                    .GridColumn(0),

                    new ShinyButton()
                        .Text(showStartPicker ? "Cancel" : "+ Start New Stock Take")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .HeightRequest(38)
                        .OnClicked(() => setShowStartPicker(!showStartPicker))
                        .GridColumn(1)
                )
                .GridRow(0),

                showStartPicker
                    ? UiHelpers.Card(
                        VStack(8,
                            Label("Choose Location for New Stock Take")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold),
                            locations.Count == 0
                                ? Label("Loading locations…").TextColor(BrandTheme.TextMuted).FontSize(12)
                                : HScrollView(
                                    HStack(8,
                                        locations.Select(loc =>
                                            new ShinyButton()
                                                .Text(loc.Name)
                                                .Type(ButtonType.Secondary)
                                                .Appearance(ButtonAppearance.Tonal)
                                                .IsBusy(starting)
                                                .HeightRequest(38)
                                                .OnClicked(() => _ = StartNewTakeAsync(loc.Id)))
                                    )
                                )
                        ),
                        padding: 14)
                        .GridRow(1)
                    : null,

                error is not null ? UiHelpers.ErrorBanner(error).GridRow(2) : null,

                new ShinyDataGrid<StockTakeRow>()
                    .ItemsSource(history)
                    .Columns($"stock-takes:{_tier}:{currency}:{BrandTheme.IsDark}", BuildDirectoryColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loadingHistory)
                    .EmptyText("No stock takes yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) _ = OpenTakeAsync(row.Id);
                    })
                    .GridRow(3)
            )
            .RowSpacing(12)
            .Padding(pad);
        }

        // ACTIVE COUNT WORKSTATION
        var rows = listData?.Rows ?? [];
        var totalScoped = Math.Max(1, listData?.TotalScoped ?? activePage?.Items.Count ?? 0);
        var countedCount = listData?.Counted ?? activePage?.Items.Count(i => i.Counted.HasValue) ?? 0;
        var uncountedCount = listData?.Uncounted ?? activePage?.Items.Count(i => !i.Counted.HasValue) ?? 0;
        var shortagesCount = listData?.Shortages ?? activePage?.Items.Count(i => (i.Difference ?? 0m) < 0m) ?? 0;
        var extrasCount = listData?.Extras ?? activePage?.Items.Count(i => (i.Difference ?? 0m) > 0m) ?? 0;
        var matchedCount = listData?.Matched ?? activePage?.Items.Count(i => i.Counted.HasValue && i.Difference == 0m) ?? 0;
        var isApplied = activePage?.CompletedAt.HasValue == true;
        var canEdit = activePage?.CanEdit == true && !isApplied;

        var selectedRow = selectedProductId.HasValue
            ? rows.FirstOrDefault(r => r.Item.ProductId == selectedProductId.Value)
            : null;
        var selectedLine = selectedRow?.Item
            ?? (selectedProductId.HasValue ? activePage?.Items.FirstOrDefault(i => i.ProductId == selectedProductId.Value) : null);

        var statusOptions = blindMode
            ? new (string Key, string Label)[] { ("all", "All"), ("uncounted", "Uncounted"), ("counted", "Counted") }
            : new (string Key, string Label)[] { ("all", "All"), ("uncounted", "Uncounted"), ("counted", "Counted"), ("differences", "Discrepancies"), ("matched", "Matched") };
        var effectiveStatus = statusOptions.Any(s => s.Key == statusFilter) ? statusFilter : "all";
        var statusIndex = Math.Max(0, Array.FindIndex(statusOptions, s => s.Key == effectiveStatus));

        IReadOnlyList<DataGridColumn> BuildWorkstationColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Product",
                    PropertyName = nameof(StockTakeLine.Name),
                    Width = new GridLength(2.0, GridUnitType.Star),
                    ValueGetter = x => ((StockTakeListRow)x).Item.Name
                },
                new()
                {
                    Title = "Barcode",
                    PropertyName = nameof(StockTakeLine.Barcode),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((StockTakeListRow)x).Item.Barcode
                }
            };

            if (!blindMode)
            {
                cols.Add(new()
                {
                    Title = "Expected",
                    PropertyName = nameof(StockTakeLine.Expected),
                    Width = new GridLength(0.9, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((StockTakeListRow)x).Item.Expected,
                    TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                });
            }

            cols.Add(new()
            {
                Title = "Counted",
                PropertyName = nameof(StockTakeLine.Counted),
                Width = new GridLength(0.9, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((StockTakeListRow)x).Item.Counted,
                TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—",
                CellStyle = x => x is StockTakeListRow r && r.Item.Counted.HasValue
                    ? new DataGridCellStyle { TextColor = BrandTheme.PrimaryText, FontAttributes = FontAttributes.Bold }
                    : null
            });

            if (!blindMode)
            {
                cols.Add(new()
                {
                    Title = "Diff",
                    PropertyName = nameof(StockTakeLine.Difference),
                    Width = new GridLength(0.8, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((StockTakeListRow)x).Item.Difference,
                    TextFormatter = v => v is decimal d ? $"{d:+0.##;-0.##;0}" : "—",
                    CellStyle = x => x is StockTakeListRow r && r.Item.Difference.HasValue
                        ? new DataGridCellStyle
                        {
                            TextColor = r.Item.Difference < 0m ? BrandTheme.Danger : r.Item.Difference > 0m ? BrandTheme.Success : BrandTheme.TextSecondary,
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                });
                cols.Add(new()
                {
                    Title = "Value Impact",
                    PropertyName = "ValueImpact",
                    Width = new GridLength(1.1, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((StockTakeListRow)x).Item.Value,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
            }

            return cols;
        }

        IReadOnlyList<DataGridSummaryRow> BuildSummaryRows()
        {
            if (blindMode) return [];
            var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
            row.Cells.Add(new DataGridSummaryCell { Column = nameof(StockTakeLine.Name), Text = "Total Impact", Bold = true });
            row.Cells.Add(new DataGridSummaryCell
            {
                Column = "ValueImpact",
                Aggregate = DataGridAggregateType.Sum,
                StringFormat = "N2",
                Bold = true,
                Alignment = DataGridCellAlignment.End
            });
            return [row];
        }

        VisualNode RenderCountPad()
        {
            if (selectedLine is null)
            {
                return UiHelpers.EmptyState("Select an item", "Tap a row in the table or scan a barcode to enter counts.");
            }

            var currentVal = ParseNullableDecimal(padQtyText) ?? 0m;
            return UiHelpers.Card(
                VStack(10,
                    VStack(2,
                        Label(selectedLine.Name)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation),
                        Label($"{selectedLine.Barcode ?? "No barcode"} · {selectedLine.Unit}")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                    ),
                    !blindMode
                        ? HStack(8,
                            new PillView().Text($"Expected: {selectedLine.Expected:0.##}").Type(PillType.Info).FontSize(10),
                            selectedLine.Difference.HasValue
                                ? new PillView()
                                    .Text($"Diff: {selectedLine.Difference.Value:+0.##;-0.##;0}")
                                    .Type(selectedLine.Difference.Value < 0m ? PillType.Critical : selectedLine.Difference.Value > 0m ? PillType.Success : PillType.Info)
                                    .FontSize(10)
                                : null
                        )
                        : null,

                    Grid("Auto", "Auto,*,Auto",
                        StepperBtn("−", () => setPadQtyText(Math.Max(0m, currentVal - 1m).ToString("0.##", CultureInfo.InvariantCulture)))
                            .GridColumn(0),
                        new ShinyTextEntry()
                            .Placeholder("Counted qty")
                            .Text(padQtyText)
                            .OnTextChanged((_, e) => setPadQtyText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42)
                            .GridColumn(1),
                        StepperBtn("+", () => setPadQtyText((currentVal + 1m).ToString("0.##", CultureInfo.InvariantCulture)))
                            .GridColumn(2)
                    )
                    .ColumnSpacing(8),

                    canEdit
                        ? VStack(6,
                            Grid("Auto", "*,*",
                                new ShinyButton()
                                    .Text("Mark 0")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(36)
                                    .OnClicked(() => SaveCountAsync(selectedLine.ProductId, 0m, $"{selectedLine.Name} marked 0"))
                                    .GridColumn(0),
                                new ShinyButton()
                                    .Text("Clear")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(36)
                                    .OnClicked(() => SaveCountAsync(selectedLine.ProductId, null, $"{selectedLine.Name} cleared"))
                                    .GridColumn(1)
                            )
                            .ColumnSpacing(6),
                            new ShinyButton()
                                .Text(busyAction ? "Saving…" : "Save Count")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(busyAction)
                                .HeightRequest(42)
                                .HFill()
                                .OnClicked(() => SaveCountAsync(selectedLine.ProductId, ParseNullableDecimal(padQtyText), $"Saved {selectedLine.Name}"))
                        )
                        : Label("This stock take is applied and read-only.")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                ),
                padding: 14);
        }

        // 2-STEP REVIEW DISCREPANCIES VIEW BEFORE FINAL APPLY
        if (reviewMode && activePage is not null)
        {
            var discrepancies = activePage.Items
                .Where(i => i.Counted.HasValue && (i.Difference ?? 0m) != 0m)
                .OrderBy(i => i.Value ?? 0m)
                .ToList();
            var netVariance = activePage.Items.Sum(i => i.Value ?? 0m);

            IReadOnlyList<DataGridColumn> BuildReviewCols() =>
            [
                new() { Title = "Product", PropertyName = nameof(StockTakeLine.Name), Width = new GridLength(2.0, GridUnitType.Star), ValueGetter = x => ((StockTakeLine)x).Name },
                new() { Title = "Expected", PropertyName = nameof(StockTakeLine.Expected), Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockTakeLine)x).Expected, TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—" },
                new() { Title = "Counted", PropertyName = nameof(StockTakeLine.Counted), Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockTakeLine)x).Counted, TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—" },
                new()
                {
                    Title = "Diff",
                    PropertyName = nameof(StockTakeLine.Difference),
                    Width = new GridLength(0.85, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((StockTakeLine)x).Difference,
                    TextFormatter = v => v is decimal d ? $"{d:+0.##;-0.##;0}" : "—",
                    CellStyle = x => x is StockTakeLine l
                        ? new DataGridCellStyle { TextColor = (l.Difference ?? 0m) < 0m ? BrandTheme.Danger : BrandTheme.Success, FontAttributes = FontAttributes.Bold }
                        : null
                },
                new()
                {
                    Title = "Impact",
                    PropertyName = nameof(StockTakeLine.Value),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((StockTakeLine)x).Value,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                }
            ];

            return Grid("Auto,Auto,*,Auto", "*",
                Grid("Auto", "*,Auto",
                    VStack(2,
                        Label($"Review Discrepancies · {activePage.Location}")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(16)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Verify every variance before applying permanent stock adjustments.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                    ).GridColumn(0),
                    new ShinyButton()
                        .Text("← Back to Counting")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(36)
                        .OnClicked(() => setReviewMode(false))
                        .GridColumn(1)
                ).GridRow(0),

                Grid(_tier == LayoutTier.Phone ? "Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*,*" : "*,*,*,*",
                    UiHelpers.KpiTile("Counted", $"{countedCount}", $"{uncountedCount} uncounted", BrandTheme.Info, compact: _tier == LayoutTier.Phone).GridRow(0).GridColumn(0),
                    UiHelpers.KpiTile("Shortages", $"{shortagesCount}", "Negative variance", BrandTheme.Danger, compact: _tier == LayoutTier.Phone).GridRow(0).GridColumn(1),
                    UiHelpers.KpiTile("Extras", $"{extrasCount}", "Positive variance", BrandTheme.Warning, compact: _tier == LayoutTier.Phone).GridRow(_tier == LayoutTier.Phone ? 1 : 0).GridColumn(_tier == LayoutTier.Phone ? 0 : 2),
                    UiHelpers.KpiTile("Net Variance", UiHelpers.Money(netVariance, currency), $"{discrepancies.Count} item(s)", netVariance < 0m ? BrandTheme.Danger : BrandTheme.Success, compact: _tier == LayoutTier.Phone).GridRow(_tier == LayoutTier.Phone ? 1 : 0).GridColumn(_tier == LayoutTier.Phone ? 1 : 3)
                ).ColumnSpacing(8).RowSpacing(8).GridRow(1),

                new ShinyDataGrid<StockTakeLine>()
                    .ItemsSource(discrepancies)
                    .Columns($"st-review:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReviewCols)
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.None)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .EmptyText("No discrepancies found — all counted items match expected stock!")
                    .GridRow(2),

                Grid("Auto", "*,Auto",
                    (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().Color(Colors.Transparent)).GridColumn(0),
                    new ShinyButton()
                        .Text(busyAction ? "Applying…" : "Confirm & Apply")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(busyAction)
                        .HeightRequest(44)
                        .OnClicked(ApplyTakeAsync)
                        .GridColumn(1)
                ).ColumnSpacing(10).GridRow(3)
            )
            .RowSpacing(12)
            .Padding(pad);
        }

        var totalBrowsePages = listData is null ? 1 : Math.Max(1, (int)Math.Ceiling(listData.Count / (double)Math.Max(1, listData.PageSize)));

        return Grid("Auto,Auto,Auto,*,Auto,Auto", "*",
            // Row 0: Header toolbar
            HScrollView(
                HStack(8,
                    new ShinyButton()
                        .Text("← All Takes")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .OnClicked(() =>
                        {
                            setActiveTakeId(null);
                            setActivePage(null);
                            setListData(null);
                            setSelectedProductId(null);
                            _ = LoadHistoryAsync();
                        }),
                    VStack(0,
                        Label($"{activePage?.Location ?? $"Take #{activeTakeId}"}")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold),
                        Label(activePage is not null ? activePage.Date.ToString("yyyy-MM-dd") : "")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(10)
                    )
                    .VCenter(),
                    new PillView()
                        .Text(isApplied ? "APPLIED" : "DRAFT")
                        .Type(isApplied ? PillType.Success : PillType.Warning)
                        .FontSize(10)
                        .VCenter(),
                    UiHelpers.Chip(blindMode ? "Blind ON" : "Blind Count", blindMode, () => setBlindMode(!blindMode))
                        .VCenter(),
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("Scan +1").HeightRequest(32),
                        new ShinyButton().Text("Search & Type").HeightRequest(32)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(inputMode == "type" ? 1 : 0)
                    .OnSelectionChanged((_, e) => setInputMode(e.SelectedIndex == 1 ? "type" : "scan"))
                    .VCenter(),
                    new ShinyButton()
                        .Text("Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .IsEnabled(!busyAction)
                        .OnClicked(RefreshTakeAsync)
                        .VCenter()
                )
            )
            .GridRow(0),

            // Row 1: ProgressBar + live stats
            VStack(6,
                new ShinyProgressBar()
                    .Minimum(0)
                    .Maximum(totalScoped)
                    .Value(countedCount)
                    .TrackHeight(8)
                    .CornerRadius(4)
                    .BarColor(BrandTheme.Primary)
                    .TrackColor(BrandTheme.SurfaceSubtle),

                HScrollView(
                    HStack(8,
                        new PillView().Text($"Counted: {countedCount}").Type(PillType.Info).FontSize(10),
                        new PillView().Text($"Uncounted: {uncountedCount}").Type(PillType.Info).FontSize(10),
                        !blindMode ? new PillView().Text($"Shortages: {shortagesCount}").Type(PillType.Critical).FontSize(10) : null,
                        !blindMode ? new PillView().Text($"Extras: {extrasCount}").Type(PillType.Warning).FontSize(10) : null,
                        !blindMode ? new PillView().Text($"Matched: {matchedCount}").Type(PillType.Success).FontSize(10) : null
                    )
                ),
                error is not null ? UiHelpers.ErrorBanner(error) : null
            )
            .GridRow(1),

            // Row 2: Status filter ButtonGroup + Category Picker + Search/Scan input
            Grid(_tier == LayoutTier.Phone ? "Auto,Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*" : "Auto,200,*",
                HScrollView(
                    new ButtonGroup(
                        statusOptions.Select(s => new ShinyButton().Text(s.Label).HeightRequest(32)).ToArray()
                    )
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(statusIndex)
                    .OnSelectionChanged((_, e) =>
                    {
                        if (e.SelectedIndex >= 0 && e.SelectedIndex < statusOptions.Length)
                        {
                            var next = statusOptions[e.SelectedIndex].Key;
                            setStatusFilter(next);
                            if (activeTakeId.HasValue)
                            {
                                _ = DebouncedBrowseAsync(activeTakeId.Value, searchText, next, categoryFilterId, 1);
                            }
                        }
                    })
                )
                .GridRow(0)
                .GridColumn(0),

                new SearchablePicker<Lookup>()
                    .Items(listData?.Categories ?? [])
                    .IdSelector(c => c.Id)
                    .LabelSelector(c => c.Name)
                    .SelectedId(categoryFilterId)
                    .AllLabel("All Categories")
                    .AllowClear()
                    .SearchPlaceholder("Filter category…")
                    .OnSelectedId(id =>
                    {
                        setCategoryFilterId(id);
                        if (activeTakeId.HasValue)
                        {
                            _ = BrowseAsync(activeTakeId.Value, searchText, effectiveStatus, id, 1, CancellationToken.None);
                        }
                    })
                    .GridRow(_tier == LayoutTier.Phone ? 1 : 0)
                    .GridColumn(_tier == LayoutTier.Phone ? 0 : 1),

                Grid("Auto", "*,Auto",
                    new ShinyTextEntry()
                        .Placeholder(inputMode == "scan" ? "Scan barcode for +1…" : "Search name or barcode…")
                        .Text(searchText)
                        .OnTextChanged((_, e) =>
                        {
                            var val = e.NewTextValue ?? string.Empty;
                            setSearchText(val);
                            if (activeTakeId.HasValue && inputMode == "type")
                            {
                                _ = DebouncedBrowseAsync(activeTakeId.Value, val, effectiveStatus, categoryFilterId, 1);
                            }
                        })
                        .HeightRequest(40)
                        .GridColumn(0),
                    inputMode == "scan"
                        ? new ShinyButton()
                            .Text("Scan +1")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(40)
                            .Margin(6, 0, 0, 0)
                            .OnClicked(HandleScanPlusOneAsync)
                            .GridColumn(1)
                        : null
                )
                .GridRow(_tier == LayoutTier.Phone ? 2 : 0)
                .GridColumn(_tier == LayoutTier.Phone ? 0 : 2)
            )
            .ColumnSpacing(10)
            .RowSpacing(8)
            .GridRow(2),

            // Row 3: Split DataGrid + Count Pad
            (_tier != LayoutTier.Phone
                ? Grid("*", "3*,1.4*",
                    new ShinyDataGrid<StockTakeListRow>()
                        .ItemsSource(rows)
                        .Columns($"st-work:{_tier}:{blindMode}:{currency}:{BrandTheme.IsDark}", BuildWorkstationColumns)
                        .SummaryRows(BuildSummaryRows)
                        .SortMode(DataGridSortMode.Single)
                        .FilterMode(DataGridFilterMode.Toolbar)
                        .SelectionMode(DataGridSelectionMode.Single)
                        .Striped(true)
                        .Bordered(true)
                        .IsLoading(loadingActive)
                        .EmptyText("No items in this filter")
                        .OnItemSelected(row =>
                        {
                            if (row is not null)
                            {
                                setSelectedProductId(row.Item.ProductId);
                                setPadQtyText(row.Item.Counted.HasValue ? row.Item.Counted.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
                            }
                        })
                        .GridColumn(0),

                    ScrollView(
                        VStack(RenderCountPad()).VStart()
                    )
                    .GridColumn(1)
                )
                .ColumnSpacing(12)
                : Grid("*,Auto", "*",
                    new ShinyDataGrid<StockTakeListRow>()
                        .ItemsSource(rows)
                        .Columns($"st-work:{_tier}:{blindMode}:{currency}:{BrandTheme.IsDark}", BuildWorkstationColumns)
                        .SummaryRows(BuildSummaryRows)
                        .SortMode(DataGridSortMode.Single)
                        .FilterMode(DataGridFilterMode.Toolbar)
                        .SelectionMode(DataGridSelectionMode.Single)
                        .Striped(true)
                        .Bordered(true)
                        .Dense(true)
                        .IsLoading(loadingActive)
                        .EmptyText("No items in this filter")
                        .OnItemSelected(row =>
                        {
                            if (row is not null)
                            {
                                setSelectedProductId(row.Item.ProductId);
                                setPadQtyText(row.Item.Counted.HasValue ? row.Item.Counted.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
                            }
                        })
                        .GridRow(0),

                    selectedLine is not null ? RenderCountPad().GridRow(1) : null
                )
                .RowSpacing(8))
                .GridRow(3),

            // Row 4: Pagination footer
            listData is not null
                ? Grid("Auto", "Auto,*,Auto",
                    new ShinyButton()
                        .Text("Prev")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsEnabled(browsePage > 1)
                        .HeightRequest(34)
                        .OnClicked(() =>
                        {
                            if (activeTakeId.HasValue)
                            {
                                _ = BrowseAsync(activeTakeId.Value, searchText, effectiveStatus, categoryFilterId, Math.Max(1, browsePage - 1), CancellationToken.None);
                            }
                        })
                        .GridColumn(0),
                    Label($"Page {browsePage} of {totalBrowsePages} · {listData.Count} matching")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(12)
                        .HCenter()
                        .VCenter()
                        .GridColumn(1),
                    new ShinyButton()
                        .Text("Next")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsEnabled(browsePage < totalBrowsePages)
                        .HeightRequest(34)
                        .OnClicked(() =>
                        {
                            if (activeTakeId.HasValue)
                            {
                                _ = BrowseAsync(activeTakeId.Value, searchText, effectiveStatus, categoryFilterId, Math.Min(totalBrowsePages, browsePage + 1), CancellationToken.None);
                            }
                        })
                        .GridColumn(2)
                ).GridRow(4)
                : null,

            // Row 5: Footer Actions (only when CanEdit)
            canEdit
                ? Grid("Auto", "Auto,*,Auto,Auto",
                    new ShinyButton()
                        .Text("Delete Unapplied")
                        .Type(ButtonType.Critical)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(40)
                        .IsEnabled(!busyAction)
                        .OnClicked(DeleteDraftAsync)
                        .GridColumn(0),
                    BoxView().Color(Colors.Transparent).GridColumn(1),
                    new ShinyButton()
                        .Text("Save")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(40)
                        .IsEnabled(!busyAction)
                        .OnClicked(SaveAllAsync)
                        .GridColumn(2),
                    new ShinyButton()
                        .Text("Review Discrepancies →")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsEnabled(!busyAction)
                        .HeightRequest(40)
                        .OnClicked(() => setReviewMode(true))
                        .GridColumn(3)
                )
                .ColumnSpacing(8)
                .GridRow(5)
                : null
        )
        .RowSpacing(10)
        .Padding(pad);
    }

    private static VisualNode StepperBtn(string text, Action onTap) =>
        Border(
            Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(16)
                .FontAttributes(FontAttributes.Bold)
                .HCenter()
                .VCenter()
        )
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(8))
        .WidthRequest(38)
        .HeightRequest(42)
        .OnTapped(onTap);
}
