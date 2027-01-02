using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using POSApp.Maui.Components;
using POSApp.Maui.Resources.Styles;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Controls;

/// <summary>
/// Sort option displayed inside <see cref="ServerTableToolbar"/>.
/// </summary>
public sealed record SortOption(string Key, string Label, bool DefaultDescending = false);

/// <summary>
/// Reusable mobile-friendly toolbar rendered above server-paginated tables.
/// Provides optional search input, prominent sort dropdown with direction toggle,
/// optional filter toggle button with active filter badge, and a clear action.
/// </summary>
public sealed class ServerTableToolbar : HookComponent
{
    private sealed record IndexedSortOption(int Index, SortOption Option);

    private LayoutTier _tier = LayoutTier.Desktop;
    private string? _searchText;
    private string _searchPlaceholder = "Search…";
    private bool _showSearch = true;
    private Action<string>? _onSearchChanged;

    private IReadOnlyList<SortOption> _sortOptions = [];
    private string? _sortKey;
    private bool _sortDescending;
    private Action<string, bool>? _onSortChanged;

    private bool _showFiltersButton;
    private bool _filtersOpen;
    private int _activeFilterCount;
    private Action? _onToggleFilters;
    private Action? _onClear;

    public ServerTableToolbar Tier(LayoutTier tier) { _tier = tier; return this; }
    public ServerTableToolbar SearchText(string? text) { _searchText = text; return this; }
    public ServerTableToolbar SearchPlaceholder(string placeholder) { _searchPlaceholder = placeholder; return this; }
    public ServerTableToolbar ShowSearch(bool show = true) { _showSearch = show; return this; }
    public ServerTableToolbar OnSearchChanged(Action<string> callback) { _onSearchChanged = callback; return this; }

    public ServerTableToolbar SortOptions(IReadOnlyList<SortOption> options) { _sortOptions = options; return this; }
    public ServerTableToolbar SortKey(string? key) { _sortKey = key; return this; }
    public ServerTableToolbar SortDescending(bool descending) { _sortDescending = descending; return this; }
    public ServerTableToolbar OnSortChanged(Action<string, bool> callback) { _onSortChanged = callback; return this; }

    public ServerTableToolbar ShowFiltersButton(bool show = true) { _showFiltersButton = show; return this; }
    public ServerTableToolbar FiltersOpen(bool open) { _filtersOpen = open; return this; }
    public ServerTableToolbar ActiveFilterCount(int count) { _activeFilterCount = Math.Max(0, count); return this; }
    public ServerTableToolbar OnToggleFilters(Action callback) { _onToggleFilters = callback; return this; }
    public ServerTableToolbar OnClear(Action callback) { _onClear = callback; return this; }

    public override VisualNode Render()
    {
        var isPhone = _tier == LayoutTier.Phone;
        var hasSearch = _showSearch && _onSearchChanged is not null;
        var hasSort = _sortOptions.Count > 0 && _onSortChanged is not null;
        var hasActiveSearch = !string.IsNullOrWhiteSpace(_searchText);
        var showClear = _onClear is not null && (hasActiveSearch || _activeFilterCount > 0);

        VisualNode? searchNode = hasSearch
            ? new ShinyTextEntry()
                .Placeholder(_searchPlaceholder)
                .Text(_searchText ?? string.Empty)
                .OnTextChanged((_, e) => _onSearchChanged?.Invoke(e.NewTextValue ?? string.Empty))
                .HeightRequest(38)
            : null;

        VisualNode? sortNode = null;
        if (hasSort)
        {
            var indexed = _sortOptions
                .Select((opt, idx) => new IndexedSortOption(idx + 1, opt))
                .ToList();
            var selectedIdx = indexed.FirstOrDefault(x => string.Equals(x.Option.Key, _sortKey, StringComparison.OrdinalIgnoreCase))?.Index
                ?? indexed[0].Index;
            var currentKey = indexed.First(x => x.Index == selectedIdx).Option.Key;

            var picker = new SearchablePicker<IndexedSortOption>()
                .Items(indexed)
                .IdSelector(x => x.Index)
                .LabelSelector(x => $"Sort: {x.Option.Label}")
                .SelectedId(selectedIdx)
                .Title("Sort By")
                .Placeholder("Sort…")
                .SearchPlaceholder("Find sort option…")
                .Compact(true)
                .OnSelectedItem(picked =>
                {
                    if (picked is null) return;
                    if (string.Equals(picked.Option.Key, currentKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _onSortChanged?.Invoke(picked.Option.Key, !_sortDescending);
                    }
                    else
                    {
                        _onSortChanged?.Invoke(picked.Option.Key, picked.Option.DefaultDescending);
                    }
                });

            var dirBtn = Border(
                Label(_sortDescending ? "↓" : "↑")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold)
                    .HCenter()
                    .VCenter()
            )
            .WidthRequest(38)
            .HeightRequest(38)
            .BackgroundColor(BrandTheme.SurfaceSubtle)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .OnTapped(() => _onSortChanged?.Invoke(currentKey, !_sortDescending));

            sortNode = Grid("Auto", "*,38",
                picker.GridColumn(0),
                dirBtn.GridColumn(1)
            )
            .ColumnSpacing(6);
        }

        VisualNode? filterNode = null;
        if (_showFiltersButton && _onToggleFilters is not null)
        {
            var filterLabel = _activeFilterCount > 0 ? $"Filters ({_activeFilterCount})" : "Filters";
            var active = _filtersOpen || _activeFilterCount > 0;
            filterNode = Border(
                Label(filterLabel)
                    .TextColor(active ? BrandTheme.PrimarySoftFg : BrandTheme.TextPrimary)
                    .FontSize(12)
                    .FontAttributes(active ? FontAttributes.Bold : FontAttributes.None)
                    .Padding(12, 0)
                    .HCenter()
                    .VCenter()
            )
            .HeightRequest(38)
            .BackgroundColor(active ? BrandTheme.PrimarySoft : BrandTheme.SurfaceSubtle)
            .Stroke(active ? BrandTheme.PrimarySoftBorder : BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .OnTapped(() => _onToggleFilters?.Invoke());
        }

        VisualNode? clearNode = showClear
            ? Border(
                Label("Clear")
                    .TextColor(BrandTheme.DangerSoftFg)
                    .FontSize(12)
                    .FontAttributes(FontAttributes.Bold)
                    .Padding(12, 0)
                    .HCenter()
                    .VCenter()
            )
            .HeightRequest(38)
            .BackgroundColor(BrandTheme.DangerSoft)
            .Stroke(BrandTheme.DangerSoftBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .OnTapped(() => _onClear?.Invoke())
            : null;

        if (isPhone)
        {
            var actionParts = new List<VisualNode>();
            if (sortNode is not null) actionParts.Add(sortNode);
            if (filterNode is not null) actionParts.Add(filterNode);
            if (clearNode is not null) actionParts.Add(clearNode);

            return Border(
                VStack(8,
                    searchNode,
                    actionParts.Count > 0
                        ? (sortNode is not null && (filterNode is not null || clearNode is not null)
                            ? Grid("Auto", filterNode is not null && clearNode is not null ? "*,Auto,Auto" : "*,Auto",
                                [
                                    sortNode.GridColumn(0),
                                    ..(filterNode is not null ? [filterNode.GridColumn(1)] : Array.Empty<VisualNode>()),
                                    ..(clearNode is not null ? [clearNode.GridColumn(filterNode is not null ? 2 : 1)] : Array.Empty<VisualNode>())
                                ])
                                .ColumnSpacing(6)
                            : HStack(6, actionParts.ToArray()))
                        : null
                )
                .Padding(10)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
        }

        var cols = new List<string>();
        var children = new List<VisualNode>();
        var colIdx = 0;

        if (searchNode is not null)
        {
            cols.Add("*");
            children.Add(searchNode.GridColumn(colIdx++));
        }
        else
        {
            cols.Add("*");
            children.Add(BoxView().Color(Microsoft.Maui.Graphics.Colors.Transparent).GridColumn(colIdx++));
        }

        if (sortNode is not null)
        {
            cols.Add("250");
            children.Add(sortNode.GridColumn(colIdx++));
        }
        if (filterNode is not null)
        {
            cols.Add("Auto");
            children.Add(filterNode.GridColumn(colIdx++));
        }
        if (clearNode is not null)
        {
            cols.Add("Auto");
            children.Add(clearNode.GridColumn(colIdx++));
        }

        return Border(
            Grid("Auto", string.Join(",", cols), [.. children])
                .ColumnSpacing(8)
                .Padding(10)
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
    }
}
