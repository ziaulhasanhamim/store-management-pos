using System.Globalization;
using System.Runtime.CompilerServices;
using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.DataGrid;
using NativeDataGrid = Shiny.Maui.Controls.DataGrid.DataGrid;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor <see cref="Component"/> composing the bare <see cref="DataGrid"/> wrapper.
/// All customization (guarded <c>ColumnsKey</c> diffing, summary rows, selection callbacks,
/// and <see cref="TemplateHost"/> ValueGetter + CellStyle rendering) lives here.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed class ShinyDataGrid<T> : Component where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public string? AppliedColumnsKey;
        public Action<T?>? OnSelected;
        public Action<IReadOnlyList<T>>? OnSelectionChanged;
    }

    private static readonly ConditionalWeakTable<NativeDataGrid, GridBag> Bags = new();
    private static readonly Color DarkDefaultCellText = Color.FromArgb("#CBD5E1");
    private static readonly Color LightDefaultCellText = Color.FromArgb("#475569");

    private NativeDataGrid? _native;
    private IReadOnlyList<T> _items = [];
    private DataGridSortMode _sortMode = DataGridSortMode.Single;
    private DataGridFilterMode _filterMode = DataGridFilterMode.Menu;
    private DataGridSelectionMode _selectionMode = DataGridSelectionMode.Single;
    private bool _striped = true;
    private bool _bordered = true;
    private bool _dense;
    private bool _horizontalScroll;
    private int _frozenColumns;
    private int _pageSize;
    private double? _rowHeight;
    private bool _isLoading;
    private string _emptyText = "No records found";
    private Thickness? _margin;
    private string _columnsKey = string.Empty;
    private Func<IReadOnlyList<DataGridColumn>>? _buildColumns;
    private Func<IReadOnlyList<DataGridSummaryRow>>? _buildSummaryRows;
    private Action<T?>? _onItemSelected;
    private Action<IReadOnlyList<T>>? _onSelectionChanged;

    public ShinyDataGrid<T> ItemsSource(IReadOnlyList<T> items) { _items = items; return this; }
    public ShinyDataGrid<T> SortMode(DataGridSortMode mode) { _sortMode = mode; return this; }
    public ShinyDataGrid<T> FilterMode(DataGridFilterMode mode) { _filterMode = mode; return this; }
    public ShinyDataGrid<T> SelectionMode(DataGridSelectionMode mode) { _selectionMode = mode; return this; }
    public ShinyDataGrid<T> Striped(bool striped) { _striped = striped; return this; }
    public ShinyDataGrid<T> Bordered(bool bordered) { _bordered = bordered; return this; }
    public ShinyDataGrid<T> Dense(bool dense) { _dense = dense; return this; }
    public ShinyDataGrid<T> HorizontalScroll(bool horizontalScroll) { _horizontalScroll = horizontalScroll; return this; }
    public ShinyDataGrid<T> FrozenColumns(int count) { _frozenColumns = Math.Max(0, count); return this; }
    public ShinyDataGrid<T> PageSize(int size) { _pageSize = Math.Max(0, size); return this; }
    public ShinyDataGrid<T> RowHeight(double height) { if (height > 0) _rowHeight = height; return this; }
    public ShinyDataGrid<T> IsLoading(bool loading) { _isLoading = loading; return this; }
    public ShinyDataGrid<T> EmptyText(string text) { _emptyText = text; return this; }
    public ShinyDataGrid<T> Margin(Thickness margin) { _margin = margin; return this; }
    public ShinyDataGrid<T> Margin(double uniform) { _margin = new Thickness(uniform); return this; }
    public ShinyDataGrid<T> Margin(double horizontal, double vertical) { _margin = new Thickness(horizontal, vertical); return this; }
    public ShinyDataGrid<T> Margin(double left, double top, double right, double bottom) { _margin = new Thickness(left, top, right, bottom); return this; }
    public ShinyDataGrid<T> Columns(string columnsKey, Func<IReadOnlyList<DataGridColumn>> buildColumns) { _columnsKey = columnsKey; _buildColumns = buildColumns; return this; }
    public ShinyDataGrid<T> SummaryRows(Func<IReadOnlyList<DataGridSummaryRow>> buildSummaryRows) { _buildSummaryRows = buildSummaryRows; return this; }
    public ShinyDataGrid<T> OnItemSelected(Action<T?> handler) { _onItemSelected = handler; return this; }
    public ShinyDataGrid<T> OnSelectionChanged(Action<IReadOnlyList<T>> handler) { _onSelectionChanged = handler; return this; }

    public override VisualNode Render()
    {
        var grid = new DataGrid(AttachNative)
            .ItemsSource(_items)
            .SortMode(_sortMode)
            .FilterMode(_filterMode)
            .SelectionMode(_selectionMode)
            .Striped(_striped)
            .Bordered(_bordered)
            .Dense(_dense)
            .HorizontalScroll(_horizontalScroll)
            .FrozenColumns(_frozenColumns)
            .PageSize(_pageSize)
            .IsLoading(_isLoading)
            .EmptyText(_emptyText);

        if (_rowHeight is { } rowHeight)
        {
            grid.RowHeight(rowHeight);
        }

        if (_margin is { } margin)
        {
            grid.Margin(margin);
        }

        return grid;
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        if (_native is not null)
        {
            SyncCustom(_native);
        }
    }

    protected override void OnWillUnmount()
    {
        if (_native is { } native && Bags.TryGetValue(native, out var bag))
        {
            native.SelectionChanged -= OnNativeSelectionChanged;
            bag.Initialized = false;
            bag.OnSelected = null;
            bag.OnSelectionChanged = null;
        }
        _native = null;
        base.OnWillUnmount();
    }

    private void AttachNative(NativeDataGrid? native)
    {
        if (_native is not null && !ReferenceEquals(_native, native) && Bags.TryGetValue(_native, out var prevBag))
        {
            _native.SelectionChanged -= OnNativeSelectionChanged;
            prevBag.Initialized = false;
        }

        _native = native;
        if (native is not null)
        {
            SyncCustom(native);
        }
    }

    private void SyncCustom(NativeDataGrid native)
    {
        var bag = Bags.GetOrCreateValue(native);
        bag.OnSelected = _onItemSelected;
        bag.OnSelectionChanged = _onSelectionChanged;

        if (!bag.Initialized)
        {
            bag.Initialized = true;
            native.SelectionChanged += OnNativeSelectionChanged;
        }

        if (!string.Equals(bag.AppliedColumnsKey, _columnsKey, StringComparison.Ordinal))
        {
            bag.AppliedColumnsKey = _columnsKey;
            native.Columns.Clear();
            if (_buildColumns is not null)
            {
                foreach (var col in _buildColumns())
                {
                    EnsureValueGetterCellTemplate(col, native);
                    native.Columns.Add(col);
                }
            }

            native.SummaryRows.Clear();
            if (_buildSummaryRows is not null)
            {
                foreach (var row in _buildSummaryRows())
                {
                    native.SummaryRows.Add(row);
                }
            }
        }
    }

    private static void OnNativeSelectionChanged(object? sender, DataGridSelectionChangedEventArgs e)
    {
        if (sender is not NativeDataGrid native || !Bags.TryGetValue(native, out var bag))
        {
            return;
        }

        if (bag.OnSelectionChanged is null)
        {
            bag.OnSelected?.Invoke(e.SelectedItems.OfType<T>().FirstOrDefault());
            return;
        }

        var items = e.SelectedItems.OfType<T>().ToList();
        bag.OnSelected?.Invoke(items.FirstOrDefault());
        bag.OnSelectionChanged(items);
    }

    private static Color ResolveDefaultCellTextColor()
    {
        var app = Microsoft.Maui.Controls.Application.Current;
        if (app?.Resources.TryGetValue("Shiny.Color.OnSurfaceVariant", out var v) == true && v is Color c)
        {
            return c;
        }
        return app?.RequestedTheme == AppTheme.Light ? LightDefaultCellText : DarkDefaultCellText;
    }

    private static void EnsureValueGetterCellTemplate(DataGridColumn col, NativeDataGrid native)
    {
        if (col.CellTemplate is not null || col.ValueGetter is null)
        {
            return;
        }

        var cellStyle = col.CellStyle;
        var highlight = col.Highlight;
        col.CellStyle = null;

        col.CellTemplate = new DataTemplate(() => TemplateHostCells.CreateCell<T>(typed =>
        {
            var raw = col.ValueGetter!(typed);
            var text = FormatCellValue(col, raw);
            var alignment = col.Alignment == DataGridCellAlignment.Auto
                ? (IsNumericValue(raw) ? TextAlignment.End : TextAlignment.Start)
                : ResolveInitialAlignment(col.Alignment);
            var style = cellStyle?.Invoke(typed) ?? highlight;
            var textColor = style?.TextColor ?? ResolveDefaultCellTextColor();
            var bgColor = style?.BackgroundColor
                ?? (style?.Fill is { } fill ? fill.WithAlpha((float)(style.FillOpacity ?? 0.25)) : Colors.Transparent);

            return new MauiReactor.Label(text)
                .HFill()
                .VFill()
                .VerticalTextAlignment(TextAlignment.Center)
                .HorizontalTextAlignment(alignment)
                .LineBreakMode(col.Wrap ? LineBreakMode.WordWrap : LineBreakMode.TailTruncation)
                .Padding(native.Dense ? new Thickness(10, 6) : new Thickness(16, 12))
                .MaxLines(col.MaxLines > 0 ? col.MaxLines : (col.Wrap ? -1 : 1))
                .TextColor(textColor)
                .FontAttributes(style?.FontAttributes ?? FontAttributes.None)
                .BackgroundColor(bgColor);
        }));
    }

    private static string FormatCellValue(DataGridColumn col, object? value)
    {
        if (col.TextFormatter is { } formatter)
        {
            if (value is null)
            {
                return !string.IsNullOrEmpty(col.NullText) ? col.NullText : (formatter(null) ?? string.Empty);
            }

            var formatted = formatter(value);
            return string.IsNullOrEmpty(formatted) ? (col.NullText ?? string.Empty) : WrapPrefixSuffix(col, formatted);
        }

        if (value is null || (value is string s && s.Length == 0))
        {
            return col.NullText ?? string.Empty;
        }

        var culture = col.Culture ?? CultureInfo.CurrentCulture;
        string text;
        if (!string.IsNullOrEmpty(col.StringFormat))
        {
            var fmt = col.StringFormat.Contains('{') ? col.StringFormat : "{0:" + col.StringFormat + "}";
            text = string.Format(culture, fmt, value);
        }
        else if (value is IFormattable formattable)
        {
            text = formattable.ToString(null, culture);
        }
        else
        {
            text = value.ToString() ?? string.Empty;
        }

        return string.IsNullOrEmpty(text) ? (col.NullText ?? string.Empty) : WrapPrefixSuffix(col, text);
    }

    private static string WrapPrefixSuffix(DataGridColumn col, string text) =>
        string.IsNullOrEmpty(col.Prefix) && string.IsNullOrEmpty(col.Suffix)
            ? text
            : string.Concat(col.Prefix ?? string.Empty, text, col.Suffix ?? string.Empty);

    private static TextAlignment ResolveInitialAlignment(DataGridCellAlignment alignment) => alignment switch
    {
        DataGridCellAlignment.Center => TextAlignment.Center,
        DataGridCellAlignment.End => TextAlignment.End,
        _ => TextAlignment.Start
    };

    private static bool IsNumericValue(object? value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
}
