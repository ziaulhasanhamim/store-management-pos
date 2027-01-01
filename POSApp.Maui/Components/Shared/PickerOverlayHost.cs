using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

/// <summary>
/// Top-level floating overlay host for all <see cref="SearchablePicker{T}"/> instances.
/// Renders above page content over a transparent click-outside scrim so pickers never push sibling layout.
/// </summary>
public sealed partial class PickerOverlayHost : HookComponent
{
    [Inject] PickerOverlayService _pickerOverlay;

    private int _overlayTickVersion;

    public override VisualNode Render()
    {
        var (tick, setTick) = UseState(0);
        var (query, setQuery) = UseState(string.Empty);
        var lastReqIdRef = UseRef<Guid?>(null);
        var mountedRef = UseRef(true);

        UseEffect(() =>
        {
            mountedRef.Current = true;

            void OnChanged()
            {
                if (!mountedRef.Current) return;
                var next = Interlocked.Increment(ref _overlayTickVersion);
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        setTick(next);
                    }
                });
            }

            _pickerOverlay.Changed += OnChanged;
            return () =>
            {
                mountedRef.Current = false;
                _pickerOverlay.Changed -= OnChanged;
            };
        }, []);

        _ = tick;
        var req = _pickerOverlay.Current;

        if (req is null)
        {
            lastReqIdRef.Current = null;
            return BoxView()
                .WidthRequest(0)
                .HeightRequest(0)
                .InputTransparent(true);
        }

        var activeQuery = query;
        if (lastReqIdRef.Current != req.Id)
        {
            lastReqIdRef.Current = req.Id;
            activeQuery = string.Empty;
            if (!string.IsNullOrEmpty(query))
            {
                setQuery(string.Empty);
            }
        }

        var trimmed = activeQuery.Trim();
        var filtered = string.IsNullOrEmpty(trimmed)
            ? req.Items
            : req.Items
                .Where(item =>
                    item.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                    || (item.Subtitle?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) == true))
                .ToList();

        var hasSubtitles = req.Items.Any(i => !string.IsNullOrWhiteSpace(i.Subtitle));
        var rowH = hasSubtitles ? 48 : 38;
        var listHeight = Math.Min(Math.Max(220, req.MaxListHeight), Math.Max(48, filtered.Count * rowH));

        void Close()
        {
            setQuery(string.Empty);
            _pickerOverlay.Close(req.Id);
        }

        void Pick(object? key)
        {
            var onPick = req.OnPick;
            setQuery(string.Empty);
            _pickerOverlay.Close(req.Id);
            onPick(key);
        }

        return Grid("*", "*",
            // Transparent click-outside scrim keeps background completely unchanged
            BoxView()
                .Color(Colors.Transparent)
                .HFill()
                .VFill()
                .OnTapped(Close),

            // Floating popover card
            Border(
                VStack(8,
                    // Header
                    Grid("Auto", "*,Auto",
                        Label(string.IsNullOrWhiteSpace(req.Label) ? "Select option" : req.Label!)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .VCenter()
                            .GridColumn(0),

                        new ShinyButton()
                            .Text("×")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .WidthRequest(34)
                            .HeightRequest(32)
                            .Padding(0)
                            .OnClicked(Close)
                            .GridColumn(1)
                    ),

                    // Live search box
                    new ShinyTextEntry()
                        .Placeholder(string.IsNullOrWhiteSpace(req.Placeholder) ? "Search…" : req.Placeholder)
                        .Text(activeQuery)
                        .OnTextChanged((_, e) => setQuery(e.NewTextValue ?? string.Empty))
                        .HeightRequest(40),

                    // Optional clear / "All" row
                    req.AllowClear
                        ? Border(
                            Grid("Auto", "*,Auto",
                                Label(string.IsNullOrWhiteSpace(req.AllLabel) ? "All" : req.AllLabel)
                                    .TextColor(!req.HasSelection ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(!req.HasSelection ? FontAttributes.Bold : FontAttributes.None)
                                    .LineBreakMode(LineBreakMode.TailTruncation)
                                    .VCenter()
                                    .GridColumn(0),
                                !req.HasSelection
                                    ? Label("✓")
                                        .TextColor(BrandTheme.PrimarySoftFg)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(1)
                                    : null
                            )
                            .Padding(10, 8)
                        )
                        .BackgroundColor(!req.HasSelection ? BrandTheme.PrimarySoft : BrandTheme.SurfaceSubtle)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        .OnTapped(() => Pick(null))
                        : null,

                    // Virtualized list inside bounded height
                    ContentView(
                        new ShinyVirtualizedGrid<PickerOverlayItem>()
                            .ItemsSource(filtered)
                            .ColumnCount(1)
                            .ItemSpacing(2)
                            .EmptyText("No matches")
                            .RenderItem(item =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label(item.Text)
                                                .TextColor(item.IsSelected ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .FontAttributes(item.IsSelected ? FontAttributes.Bold : FontAttributes.None)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            !string.IsNullOrWhiteSpace(item.Subtitle)
                                                ? Label(item.Subtitle)
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10)
                                                    .LineBreakMode(LineBreakMode.TailTruncation)
                                                : null
                                        )
                                        .VCenter()
                                        .GridColumn(0),
                                        item.IsSelected
                                            ? Label("✓")
                                                .TextColor(BrandTheme.PrimarySoftFg)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                                .GridColumn(1)
                                            : null
                                    )
                                    .Padding(10, 7)
                                )
                                .BackgroundColor(item.IsSelected ? BrandTheme.PrimarySoft : Colors.Transparent)
                                .StrokeThickness(0)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                .OnTapped(() => Pick(item.Key)))
                    )
                    .HeightRequest(listHeight),

                    // Footer
                    BoxView()
                        .HeightRequest(1)
                        .Color(BrandTheme.CardBorder)
                        .HFill(),

                    Grid("Auto", "*,Auto",
                        Label($"{filtered.Count} of {req.Items.Count} option(s)")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(0),

                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .OnClicked(Close)
                            .GridColumn(1)
                    )
                )
                .Padding(14)
            )
            .MaximumWidthRequest(460)
            .HFill()
            .VStart()
            .Margin(16, 72, 16, 16)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
        )
        .WithKey($"picker-overlay:{req.Id}");
    }
}
