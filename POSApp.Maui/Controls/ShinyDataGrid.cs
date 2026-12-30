using System.Globalization;
using System.Runtime.CompilerServices;
using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.DataGrid;
using ShinyDataGridControl = Shiny.Maui.Controls.DataGrid.DataGrid;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor <see cref="Component"/> composing the bare <see cref="DataGrid"/> wrapper.
/// Standard inputs use <see cref="PropAttribute"/>; guarded <c>ColumnsKey</c> diffing, summary rows,
/// selection callbacks, and <see cref="TemplateHost"/> ValueGetter + CellStyle rendering live here.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed partial class ShinyDataGrid<T> : Component where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public string? AppliedColumnsKey;
        public Action<T?>? OnSelected;
        public Action<IReadOnlyList<T>>? OnSelectionChanged;
    }

    private static readonly ConditionalWeakTable<ShinyDataGridControl, GridBag> Bags = new();
    private static readonly Color DarkDefaultCellText = Color.FromArgb("#CBD5E1");
    private static readonly Color LightDefaultCellText = Color.FromArgb("#475569");

    private ShinyDataGridControl? _control;
    private string _columnsKey = string.Empty;
    private Func<IReadOnlyList<DataGridColumn>>? _buildColumns;

    [Prop] private IReadOnlyList<T> _itemsSource = [];
    [Prop] private DataGridSortMode _sortMode = DataGridSortMode.Single;
    [Prop] private DataGridFilterMode _filterMode = DataGridFilterMode.Menu;
    [Prop] private DataGridSelectionMode _selectionMode = DataGridSelectionMode.Single;
    [Prop] private bool _striped = true;
    [Prop] private bool _bordered = true;
    [Prop] private bool _dense;
    [Prop] private bool _horizontalScroll;
    [Prop] private int _frozenColumns;
    [Prop] private int _pageSize;
    [Prop] private double? _rowHeight;
    [Prop] private bool _isLoading;
    [Prop] private string _emptyText = "No records found";
    [Prop] private Thickness? _margin;
    [Prop] private Func<IReadOnlyList<DataGridSummaryRow>>? _summaryRows;
    [Prop] private Action<T?>? _onItemSelected;
    [Prop] private Action<IReadOnlyList<T>>? _onSelectionChanged;

    public ShinyDataGrid<T> Margin(double left, double top, double right, double bottom)
    {
        _margin = new Thickness(left, top, right, bottom);
        return this;
    }

    public ShinyDataGrid<T> Columns(string columnsKey, Func<IReadOnlyList<DataGridColumn>> buildColumns)
    {
        _columnsKey = columnsKey;
        _buildColumns = buildColumns;
        return this;
    }

    public override VisualNode Render()
    {
        var grid = new DataGrid(AttachControl)
            .ItemsSource(_itemsSource)
            .SortMode(_sortMode)
            .FilterMode(_filterMode)
            .SelectionMode(_selectionMode)
            .Striped(_striped)
            .Bordered(_bordered)
            .Dense(_dense)
            .HorizontalScroll(_horizontalScroll)
            .FrozenColumns(Math.Max(0, _frozenColumns))
            .PageSize(Math.Max(0, _pageSize))
            .IsLoading(_isLoading)
            .EmptyText(_emptyText);

        if (_rowHeight is > 0 and var rowHeight)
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
        if (_control is not null)
        {
            SyncCustom(_control);
        }
    }

    protected override void OnWillUnmount()
    {
        if (_control is { } control && Bags.TryGetValue(control, out var bag))
        {
            control.SelectionChanged -= OnControlSelectionChanged;
            bag.Initialized = false;
            bag.OnSelected = null;
            bag.OnSelectionChanged = null;
        }
        _control = null;
        base.OnWillUnmount();
    }

    private void AttachControl(ShinyDataGridControl? control)
    {
        if (_control is not null && !ReferenceEquals(_control, control) && Bags.TryGetValue(_control, out var prevBag))
        {
            _control.SelectionChanged -= OnControlSelectionChanged;
            prevBag.Initialized = false;
        }

        _control = control;
        if (control is not null)
        {
            SyncCustom(control);
        }
    }

    private void SyncCustom(ShinyDataGridControl control)
    {
        var bag = Bags.GetOrCreateValue(control);
        bag.OnSelected = _onItemSelected;
        bag.OnSelectionChanged = _onSelectionChanged;

        if (!bag.Initialized)
        {
            bag.Initialized = true;
            control.SelectionChanged += OnControlSelectionChanged;
        }

        if (!string.Equals(bag.AppliedColumnsKey, _columnsKey, StringComparison.Ordinal))
        {
            bag.AppliedColumnsKey = _columnsKey;
            control.Columns.Clear();
            if (_buildColumns is not null)
            {
                foreach (var col in _buildColumns())
                {
                    EnsureValueGetterCellTemplate(col, control);
                    control.Columns.Add(col);
                }
            }

            control.SummaryRows.Clear();
            if (_summaryRows is not null)
            {
                foreach (var row in _summaryRows())
                {
                    control.SummaryRows.Add(row);
                }
            }
        }
    }

    private static void OnControlSelectionChanged(object? sender, DataGridSelectionChangedEventArgs e)
    {
        if (sender is not ShinyDataGridControl control || !Bags.TryGetValue(control, out var bag))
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

    private static void EnsureValueGetterCellTemplate(DataGridColumn col, ShinyDataGridControl control)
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
                .Padding(control.Dense ? new Thickness(10, 6) : new Thickness(16, 12))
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
