using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

/// <summary>
/// Reusable searchable dropdown picker with selected chip, optional clear button,
/// and virtualized filtered list using ShinyTextEntry + ShinyVirtualizedGrid + BrandTheme tokens.
/// </summary>
public sealed class SearchablePicker<T> : HookComponent
{
    private sealed record PickerRow(bool IsAll, int Id, string Label, string? Subtitle, T? Item, bool IsSelected);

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

        var rows = UseMemo<IReadOnlyList<PickerRow>>(() =>
        {
            var trimmed = query.Trim();
            var list = new List<PickerRow>();
            if (!string.IsNullOrEmpty(_allLabel) && string.IsNullOrEmpty(trimmed))
            {
                list.Add(new PickerRow(true, 0, _allLabel!, null, default, !_selectedId.HasValue));
            }

            foreach (var item in _items)
            {
                var label = labelFn(item);
                var sub = subFn?.Invoke(item);
                if (!string.IsNullOrEmpty(trimmed)
                    && !label.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                    && !(sub?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) == true))
                {
                    continue;
                }

                var itemId = idFn(item);
                list.Add(new PickerRow(false, itemId, label, sub, item, _selectedId == itemId));
            }

            return list;
        }, _items, query, _selectedId, _allLabel);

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

        var rowHeight = subFn is not null ? 44 : 36;
        var listHeight = Math.Min(_maxListHeight, Math.Max(rowHeight, rows.Count * rowHeight + 8));

        return VStack(4,
            Border(
                Grid("*", "*,Auto",
                    // Separate inner tap region so tapping clear '×' never bubbles into toggle
                    Border(
                        Grid("*", "*,Auto",
                            Label(displayLabel)
                                .TextColor(hasSelected ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.None)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                                .MaxLines(1)
                                .VCenter()
                                .GridColumn(0),

                            Label(expanded ? "▴" : "▾")
                                .TextColor(expanded ? BrandTheme.Primary : BrandTheme.TextMuted)
                                .FontSize(12)
                                .Margin(6, 0, 0, 0)
                                .VCenter()
                                .GridColumn(1)
                        )
                        .Padding(12, 0, (hasSelected && _allowClear) ? 6 : 12, 0)
                    )
                    .BackgroundColor(Colors.Transparent)
                    .StrokeThickness(0)
                    .OnTapped(() => setExpanded(!expanded))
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
                        .WidthRequest(26)
                        .HeightRequest(26)
                        .StrokeThickness(0)
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .StrokeShape(RoundRectangle().CornerRadius(13))
                        .Margin(0, 0, 8, 0)
                        .VCenter()
                        .OnTapped(() => Select(null, default))
                        .GridColumn(1)
                        : null
                )
            )
            .BackgroundColor(expanded ? BrandTheme.CardElevated : BrandTheme.CardSurface)
            .Stroke(expanded ? BrandTheme.Primary : BrandTheme.CardBorder)
            .StrokeThickness(expanded ? 1.5 : 1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .HeightRequest(42),

            expanded
                ? Border(
                    Grid("Auto,*,Auto", "*",
                        new ShinyTextEntry()
                            .Placeholder(_searchPlaceholder)
                            .Text(query)
                            .OnTextChanged((_, e) => setQuery(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
                            .GridRow(0),

                        ContentView(
                            new ShinyVirtualizedGrid<PickerRow>()
                                .ItemsSource(rows)
                                .ColumnCount(1)
                                .ItemSpacing(2)
                                .EmptyText("No matches")
                                .RenderItem(row =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(1,
                                                Label(row.Label)
                                                    .TextColor(row.IsSelected ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(row.IsSelected ? FontAttributes.Bold : FontAttributes.None)
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                !string.IsNullOrWhiteSpace(row.Subtitle)
                                                    ? Label(row.Subtitle)
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                                    : null
                                            )
                                            .VCenter()
                                            .GridColumn(0),
                                            row.IsSelected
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
                                    .BackgroundColor(row.IsSelected ? BrandTheme.PrimarySoft : Colors.Transparent)
                                    .StrokeThickness(0)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                    .OnTapped(() => Select(row.IsAll ? null : row.Id, row.Item)))
                        )
                        .HeightRequest(rows.Count == 0 ? 52 : listHeight)
                        .GridRow(1),

                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .HEnd()
                            .OnClicked(() =>
                            {
                                setExpanded(false);
                                setQuery(string.Empty);
                            })
                            .GridRow(2)
                    )
                    .RowSpacing(6)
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
