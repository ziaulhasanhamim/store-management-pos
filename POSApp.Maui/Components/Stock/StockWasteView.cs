using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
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
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Dedicated Damage & Waste recording screen submitting negative-quantity StockAdjustmentCommand.
/// </summary>
public sealed class StockWasteView : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var adjClient = Component.Services.GetRequiredService<IStockAdjustmentClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var canViewCost = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var pad = _tier == LayoutTier.Phone ? 14 : 20;
        var splitDesktop = _tier == LayoutTier.Desktop;

        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (workingDate, setWorkingDate) = UseState(DateOnly.FromDateTime(DateTime.Today));
        var (defaultReason, setDefaultReason) = UseState(StockAdjustmentReason.Damaged);
        var (searchResults, setSearchResults) = UseState<IReadOnlyList<StockAdjustmentProduct>>([]);
        var (searching, setSearching) = UseState(false);

        var (lines, setLines) = UseState<List<WasteLine>>([]);
        var (notes, setNotes) = UseState(string.Empty);
        var (submitting, setSubmitting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var queryRef = UseRef(string.Empty);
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

        async Task LoadOptionsAsync()
        {
            try
            {
                var locsTask = catalogClient.GetLocationsAsync(CancellationToken.None);
                Task<ReceivingOptions?> optsTask = FetchOptsAsync(receivingClient);

                static async Task<ReceivingOptions?> FetchOptsAsync(IReceivingClient client)
                {
                    try { return await client.OptionsAsync(); }
                    catch { return null; }
                }

                await Task.WhenAll(locsTask, optsTask);
                var locOpts = await locsTask;
                var recvOpts = await optsTask;
                SafeSet(() =>
                {
                    setLocations(locOpts.Locations);
                    if (!locationId.HasValue)
                    {
                        setLocationId(locOpts.SelectedLocationId ?? locOpts.Locations.FirstOrDefault()?.Id);
                    }
                    if (recvOpts?.WorkingDate is { } wd)
                    {
                        setWorkingDate(wd);
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load locations. {ex.Message}"));
            }
        }

        async Task SearchProductsAsync(int locId, string q, CancellationToken ct)
        {
            SafeSet(() => setSearching(true));
            try
            {
                var found = await adjClient.SearchAsync(locId, q.Trim(), CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearchResults(found));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setSearching(false));
            }
        }

        async Task DebouncedSearchAsync(int locId, string q)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await SearchProductsAsync(locId, q, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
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
            };
        }, []);

        UseEffect(() =>
        {
            if (!locationId.HasValue) return;
            _ = DebouncedSearchAsync(locationId.Value, queryRef.Current);
        }, [locationId ?? 0]);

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
            essentials.HapticClick();
        }

        var totalUnits = lines.Sum(l => ParseNonNeg(l.QtyText));
        var totalLoss = lines.Sum(l => ParseNonNeg(l.QtyText) * ParseNonNeg(l.CostText));

        async Task SubmitWasteAsync()
        {
            if (submitting || !locationId.HasValue) return;
            if (lines.Count == 0 || lines.Any(l => ParseNonNeg(l.QtyText) <= 0m))
            {
                SafeSet(() => setError("Add at least one item with a quantity greater than 0."));
                return;
            }
            var locName = locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Location";
            if (dialogs is not null)
            {
                var lossLine = canViewCost ? $"\nEstimated Loss: {UiHelpers.Money(totalLoss, currency)}" : "";
                var ok = await dialogs.Confirm(
                    "Record Damage & Waste",
                    $"Write off {totalUnits:0.##} unit(s) across {lines.Count} line(s) at {locName}?{lossLine}",
                    "Post Write-Off",
                    "Cancel");
                if (!ok) return;
            }

            SafeSet(() => { setSubmitting(true); setError(null); });
            try
            {
                var primaryReason = lines[0].Reason;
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
                    Date: workingDate,
                    Notes: notes.Trim(),
                    Items: entries)
                {
                    Reason = primaryReason
                };

                var result = await adjClient.CreateAsync(cmd);
                essentials.HapticLongPress();
                SafeSet(() =>
                {
                    setLines([]);
                    setNotes(string.Empty);
                });
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Waste recorded (#{result.Id}, {result.ItemCount} item(s))");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to record waste. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setSubmitting(false));
            }
        }

        VisualNode RenderSearchPane() =>
            Grid("Auto,Auto,Auto,*", "*",
                new ShinyFlexLayout([
                    ..locations.Select(loc =>
                        UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6)
                .GridRow(0),

                VStack(6,
                    HStack(8,
                        new PillView().Text($"Date: {workingDate:yyyy-MM-dd}").Type(PillType.Info).FontSize(10),
                        Label("Default reason for new lines:").TextColor(BrandTheme.TextMuted).FontSize(11).VCenter()
                    ),
                    new ShinyFlexLayout([
                        ..WasteReasons.Select(r =>
                            UiHelpers.Chip(ReasonLabel(r), defaultReason == r, () => setDefaultReason(r)))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                )
                .GridRow(1),

                new ShinyTextEntry()
                    .Placeholder("Search damaged or wasted product…")
                    .Text(queryRef.Current)
                    .OnTextChanged((_, e) =>
                    {
                        queryRef.Current = e.NewTextValue ?? string.Empty;
                        if (locationId.HasValue)
                        {
                            _ = DebouncedSearchAsync(locationId.Value, queryRef.Current);
                        }
                    })
                    .HeightRequest(42)
                    .GridRow(2),

                new ShinyVirtualizedGrid<StockAdjustmentProduct>()
                    .ItemsSource(searchResults)
                    .ColumnCount(1)
                    .ItemSpacing(6)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Searching…" : "No matching products")
                    .RenderItem(p =>
                    {
                        var meta = string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}";
                        return Border(
                            Grid("Auto", "*,Auto",
                                VStack(2,
                                    Label(p.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    Label(meta)
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                ).VCenter().GridColumn(0),
                                Label(canViewCost ? $"{UiHelpers.Money(p.Cost, currency)} · +Add" : "+ Write Off")
                                    .TextColor(BrandTheme.Danger)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(1)
                            ).ColumnSpacing(10).Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                    }, renderKey: $"{currency}:{canViewCost}")
                    .OnItemSelected(AddLine)
                    .GridRow(3)
            )
            .RowSpacing(10);

        VisualNode RenderWasteSheet() =>
            ScrollView(
                VStack(12,
                    // Live Financial Loss KPI Card
                    Grid("Auto", canViewCost ? "*,*" : "*",
                        UiHelpers.KpiTile(
                            "Units Written Off",
                            $"{totalUnits:0.##}",
                            $"{lines.Count} line(s) queued",
                            BrandTheme.Warning,
                            compact: _tier == LayoutTier.Phone).GridColumn(0),
                        canViewCost
                            ? UiHelpers.KpiTile(
                                "Financial Loss",
                                UiHelpers.Money(totalLoss, currency),
                                "Estimated stock value impact",
                                BrandTheme.Danger,
                                compact: _tier == LayoutTier.Phone).GridColumn(1)
                            : null
                    ).ColumnSpacing(10),

                    error is not null ? UiHelpers.ErrorBanner(error) : null,

                    UiHelpers.Card(
                        VStack(10,
                            Grid("Auto", "*,Auto",
                                Label($"Damage & Waste Lines ({lines.Count})")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(14)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                lines.Count > 0
                                    ? Label("Clear All")
                                        .TextColor(BrandTheme.Danger)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .OnTapped(() => setLines([]))
                                        .GridColumn(1)
                                    : null
                            ),

                            lines.Count == 0
                                ? UiHelpers.EmptyState("No waste lines yet", "Search and tap products to log damage, expiry, promo gifts, or shrinkage.")
                                : VStack(8,
                                    lines.Select(line =>
                                    {
                                        var lineLoss = ParseNonNeg(line.QtyText) * ParseNonNeg(line.CostText);
                                        return Border(
                                            VStack(8,
                                                Grid("Auto", "*,Auto",
                                                    VStack(1,
                                                        Label(line.Product.Name)
                                                            .TextColor(BrandTheme.TextPrimary)
                                                            .FontSize(13)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                                        canViewCost
                                                            ? Label($"Loss: {UiHelpers.Money(lineLoss, currency)}")
                                                                .TextColor(BrandTheme.DangerSoftFg)
                                                                .FontSize(11)
                                                            : null
                                                    ).GridColumn(0),
                                                    Label("Remove")
                                                        .TextColor(BrandTheme.Danger)
                                                        .FontSize(11)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .OnTapped(() => setLines(lines.Where(l => l.Product.Id != line.Product.Id).ToList()))
                                                        .GridColumn(1)
                                                ),
                                                // Per-line reason chips
                                                new ShinyFlexLayout([
                                                    ..WasteReasons.Select(r =>
                                                        UiHelpers.Chip(ReasonLabel(r), line.Reason == r, () =>
                                                            setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { Reason = r } : l).ToList())))
                                                ])
                                                .Wrap(FlexWrap.Wrap)
                                                .ColumnSpacing(6)
                                                .RowSpacing(6),
                                                Grid("Auto", canViewCost ? "*,*" : "*",
                                                    new ShinyTextEntry()
                                                        .Placeholder($"Qty ({line.Product.Unit})")
                                                        .Text(line.QtyText)
                                                        .OnTextChanged((_, e) =>
                                                        {
                                                            var v = e.NewTextValue ?? string.Empty;
                                                            setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { QtyText = v } : l).ToList());
                                                        })
                                                        .HeightRequest(40)
                                                        .GridColumn(0),
                                                    canViewCost
                                                        ? new ShinyTextEntry()
                                                            .Placeholder("Unit Cost")
                                                            .Text(line.CostText)
                                                            .OnTextChanged((_, e) =>
                                                            {
                                                                var v = e.NewTextValue ?? string.Empty;
                                                                setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { CostText = v } : l).ToList());
                                                            })
                                                            .HeightRequest(40)
                                                            .GridColumn(1)
                                                        : null
                                                ).ColumnSpacing(8)
                                            ).Padding(10)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                    })
                                ),

                            new ShinyTextEntry()
                                .Placeholder("Reason notes / incident details (optional)…")
                                .Text(notes)
                                .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),

                            new ShinyButton()
                                .Text(submitting ? "Recording…" : "Post Damage & Waste")
                                .Type(ButtonType.Critical)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(submitting)
                                .HeightRequest(46)
                                .HFill()
                                .OnClicked(SubmitWasteAsync)
                        ),
                        padding: 16)
                )
            );

        if (splitDesktop)
        {
            return Grid("*", "1*,1.15*",
                RenderSearchPane().GridColumn(0),
                RenderWasteSheet().GridColumn(1)
            )
            .ColumnSpacing(16)
            .Padding(pad);
        }

        return Grid("1*,1.2*", "*",
            RenderSearchPane().GridRow(0),
            RenderWasteSheet().GridRow(1)
        )
        .RowSpacing(12)
        .Padding(pad);
    }
}
