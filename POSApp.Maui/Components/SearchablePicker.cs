using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

/// <summary>
/// Reusable searchable dropdown picker with selected chip, optional clear button,
/// and untruncated filtered list using ShinyTextEntry + BrandTheme tokens.
/// </summary>
public sealed class SearchablePicker<T> : HookComponent
{
    private IReadOnlyList<T> _items = [];
    private Func<T, int>? _idSelector;
    private Func<T, string>? _labelSelector;
    private Func<T, string?>? _subtitleSelector;
    private int? _selectedId;
    private string _placeholder = "Select…";
    private string _searchPlaceholder = "Search…";
    private string? _allLabel;
    private bool _allowClear;
    private double _maxListHeight = 200;
    private Action<int?>? _onSelectedId;
    private Action<T?>? _onSelectedItem;

    public SearchablePicker<T> Items(IReadOnlyList<T> items)
    {
        _items = items;
        return this;
    }

    public SearchablePicker<T> IdSelector(Func<T, int> selector)
    {
        _idSelector = selector;
        return this;
    }

    public SearchablePicker<T> LabelSelector(Func<T, string> selector)
    {
        _labelSelector = selector;
        return this;
    }

    public SearchablePicker<T> SubtitleSelector(Func<T, string?> selector)
    {
        _subtitleSelector = selector;
        return this;
    }

    public SearchablePicker<T> SelectedId(int? id)
    {
        _selectedId = id;
        return this;
    }

    public SearchablePicker<T> Placeholder(string placeholder)
    {
        _placeholder = placeholder;
        return this;
    }

    public SearchablePicker<T> SearchPlaceholder(string placeholder)
    {
        _searchPlaceholder = placeholder;
        return this;
    }

    public SearchablePicker<T> AllLabel(string? label)
    {
        _allLabel = label;
        return this;
    }

    public SearchablePicker<T> AllowClear(bool allow = true)
    {
        _allowClear = allow;
        return this;
    }

    public SearchablePicker<T> MaxListHeight(double height)
    {
        _maxListHeight = height;
        return this;
    }

    public SearchablePicker<T> OnSelectedId(Action<int?> callback)
    {
        _onSelectedId = callback;
        return this;
    }

    public SearchablePicker<T> OnSelectedItem(Action<T?> callback)
    {
        _onSelectedItem = callback;
        return this;
    }

    public override VisualNode Render()
    {
        var (expanded, setExpanded) = UseState(false);
        var (query, setQuery) = UseState(string.Empty);

        var idFn = _idSelector ?? (_ => 0);
        var labelFn = _labelSelector ?? (item => item?.ToString() ?? "");
        var subFn = _subtitleSelector;

        T? selectedItem = default;
        var hasSelected = false;
        if (_selectedId.HasValue)
        {
            foreach (var item in _items)
            {
                if (idFn(item) == _selectedId.Value)
                {
                    selectedItem = item;
                    hasSelected = true;
                    break;
                }
            }
        }

        var trimmed = query.Trim();
        var filtered = string.IsNullOrEmpty(trimmed)
            ? _items
            : _items.Where(item =>
                labelFn(item).Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || (subFn is not null && (subFn(item)?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) == true)))
              .ToList();

        var displayLabel = hasSelected
            ? labelFn(selectedItem!)
            : _allLabel ?? _placeholder;

        void Select(int? id, T? item)
        {
            setExpanded(false);
            setQuery(string.Empty);
            _onSelectedId?.Invoke(id);
            _onSelectedItem?.Invoke(item);
        }

        return VStack(4,
            Border(
                Grid("*", "*,Auto,Auto",
                    Label(displayLabel)
                        .TextColor(hasSelected ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                        .FontSize(13)
                        .FontAttributes(FontAttributes.None)
                        .LineBreakMode(LineBreakMode.TailTruncation)
                        .MaxLines(1)
                        .VCenter()
                        .GridColumn(0),

                    (hasSelected && _allowClear)
                        ? Border(
                            Label("×")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .VCenter()
                        )
                        .WidthRequest(24)
                        .HeightRequest(24)
                        .StrokeThickness(0)
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .StrokeShape(RoundRectangle().CornerRadius(12))
                        .Margin(4, 0)
                        .VCenter()
                        .OnTapped(() => Select(null, default))
                        .GridColumn(1)
                        : null,

                    Label(expanded ? "▴" : "▾")
                        .TextColor(expanded ? BrandTheme.Primary : BrandTheme.TextMuted)
                        .FontSize(12)
                        .Margin(6, 0, 0, 0)
                        .VCenter()
                        .GridColumn(2)
                )
                .Padding(12, 0)
            )
            .BackgroundColor(expanded ? BrandTheme.CardElevated : BrandTheme.CardSurface)
            .Stroke(expanded ? BrandTheme.Primary : BrandTheme.CardBorder)
            .StrokeThickness(expanded ? 1.5 : 1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .HeightRequest(42)
            .OnTapped(() => setExpanded(!expanded)),

            expanded
                ? Border(
                    VStack(6,
                        new ShinyTextEntry()
                            .Placeholder(_searchPlaceholder)
                            .Text(query)
                            .OnTextChanged((_, e) => setQuery(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),

                        ScrollView(
                            VStack(3,
                                [
                                    !string.IsNullOrEmpty(_allLabel) && string.IsNullOrEmpty(trimmed)
                                        ? Border(
                                            Label(_allLabel!)
                                                .TextColor(!_selectedId.HasValue ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .FontAttributes(!_selectedId.HasValue ? FontAttributes.Bold : FontAttributes.None)
                                                .Padding(10, 8)
                                        )
                                        .BackgroundColor(!_selectedId.HasValue ? BrandTheme.PrimarySoft : Colors.Transparent)
                                        .StrokeThickness(0)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .OnTapped(() => Select(null, default))
                                        : null,

                                    ..filtered.Select(item =>
                                    {
                                        var itemId = idFn(item);
                                        var isSel = _selectedId == itemId;
                                        var sub = subFn?.Invoke(item);
                                        return Border(
                                            Grid("Auto", "*,Auto",
                                                VStack(1,
                                                    Label(labelFn(item))
                                                        .TextColor(isSel ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                                                        .FontSize(12)
                                                        .FontAttributes(isSel ? FontAttributes.Bold : FontAttributes.None)
                                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                                    !string.IsNullOrWhiteSpace(sub)
                                                        ? Label(sub)
                                                            .TextColor(BrandTheme.TextMuted)
                                                            .FontSize(10)
                                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                                        : null
                                                )
                                                .VCenter()
                                                .GridColumn(0),
                                                isSel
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
                                        .BackgroundColor(isSel ? BrandTheme.PrimarySoft : Colors.Transparent)
                                        .StrokeThickness(0)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .OnTapped(() => Select(itemId, item));
                                    }),

                                    filtered.Count == 0
                                        ? Label("No matches")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(12)
                                            .HCenter()
                                            .Padding(0, 10)
                                        : null
                                ]
                            )
                        )
                        .MaximumHeightRequest(_maxListHeight)
                    )
                    .Padding(8)
                )
                .BackgroundColor(BrandTheme.CardSurfaceElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                : null
        );
    }
}
