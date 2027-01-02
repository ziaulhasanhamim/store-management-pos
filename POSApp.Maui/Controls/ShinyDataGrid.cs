using System.Globalization;
using System.Text;
using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Resources.Styles;
using Shiny.Maui.Controls.DataGrid;
using ShinyDataGridControl = Shiny.Maui.Controls.DataGrid.DataGrid;

namespace POSApp.Maui.Controls;

public sealed class ShinyDataGridState<T> where T : class
{
    public ShinyDataGridControl? Control { get; set; }
    public bool SelectionSubscribed { get; set; }
    public string? AppliedColumnsKey { get; set; }
    public string? AppliedSummarySignature { get; set; }
    public bool HasAppliedSummaryRows { get; set; }
    public Action<T?>? OnSelected { get; set; }
    public Action<IReadOnlyList<T>>? OnSelectionChanged { get; set; }

    public void HandleSelectionChanged(object? sender, DataGridSelectionChangedEventArgs e)
    {
        if (OnSelectionChanged is null)
        {
            OnSelected?.Invoke(e.SelectedItems.OfType<T>().FirstOrDefault());
            return;
        }

        var items = e.SelectedItems.OfType<T>().ToList();
        OnSelected?.Invoke(items.FirstOrDefault());
        OnSelectionChanged(items);
    }
}

/// <summary>
/// MauiReactor <see cref="Component{TState}"/> composing the bare <see cref="DataGrid"/> wrapper.
/// Standard inputs use <see cref="PropAttribute"/>; guarded <c>ColumnsKey</c> diffing, summary rows,
/// selection callbacks, and lightweight plain-<see cref="Microsoft.Maui.Controls.Label"/> cell
/// templates for <c>ValueGetter</c>-only columns live here.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed partial class ShinyDataGrid<T> : Component<ShinyDataGridState<T>> where T : class
{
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
    private bool _serverPaginated;
    [Prop] private int _frozenColumns;
    [Prop] private int _pageSize;
    [Prop] private double? _rowHeight;
    [Prop] private double? _heightRequest;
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

    /// <summary>
    /// Marks this grid as server-paginated, disabling client-side sorting and column filtering
    /// so header interactions never silently sort or filter only the current page.
    /// </summary>
    public ShinyDataGrid<T> ServerPaginated(bool enabled = true)
    {
        _serverPaginated = enabled;
        if (enabled)
        {
            _sortMode = DataGridSortMode.None;
            _filterMode = DataGridFilterMode.Menu;
        }
        return this;
    }

    public override VisualNode Render()
    {
        var effectiveSort = _serverPaginated ? DataGridSortMode.None : _sortMode;
        var effectiveFilter = _serverPaginated ? DataGridFilterMode.Menu : _filterMode;

        var grid = new DataGrid(AttachControl)
            .ItemsSource(_itemsSource)
            .SortMode(effectiveSort)
            .FilterMode(effectiveFilter)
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

        if (_heightRequest is > 0 and var heightRequest)
        {
            grid.HeightRequest(heightRequest);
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
        if (State.Control is { } control)
        {
            SyncCustom(control);
        }
    }

    protected override void OnWillUnmount()
    {
        DetachSelectionHandler();
        State.OnSelected = null;
        State.OnSelectionChanged = null;
        State.Control = null;
        base.OnWillUnmount();
    }

    private void AttachControl(ShinyDataGridControl? control)
    {
        if (State.Control is not null && !ReferenceEquals(State.Control, control))
        {
            DetachSelectionHandler();
        }

        State.Control = control;
        if (control is not null)
        {
            SyncCustom(control);
        }
    }

    private void DetachSelectionHandler()
    {
        if (State.Control is { } previous && State.SelectionSubscribed)
        {
            previous.SelectionChanged -= State.HandleSelectionChanged;
            State.SelectionSubscribed = false;
        }
    }

    private void SyncCustom(ShinyDataGridControl control)
    {
        State.OnSelected = _onItemSelected;
        State.OnSelectionChanged = _onSelectionChanged;

        if (!State.SelectionSubscribed)
        {
            State.SelectionSubscribed = true;
            control.SelectionChanged += State.HandleSelectionChanged;
        }

        var effectiveColumnsKey = $"{_columnsKey}|dark:{(BrandTheme.IsDark ? 1 : 0)}|srv:{(_serverPaginated ? 1 : 0)}";
        var columnsChanged = !string.Equals(State.AppliedColumnsKey, effectiveColumnsKey, StringComparison.Ordinal);
        if (columnsChanged)
        {
            State.AppliedColumnsKey = effectiveColumnsKey;
            control.Columns.Clear();
            var hasWrapColumn = false;
            if (_buildColumns is not null)
            {
                foreach (var col in _buildColumns())
                {
                    if (_serverPaginated)
                    {
                        col.Sortable = false;
                        col.Filterable = false;
                    }
                    if (col.Wrap) hasWrapColumn = true;
                    EnsureValueGetterCellTemplate(col, control);
                    control.Columns.Add(col);
                }
            }

            if (hasWrapColumn && (!_rowHeight.HasValue || _rowHeight.Value < 54))
            {
                control.RowHeight = 56;
            }
        }

        if (_summaryRows is not null)
        {
            var rows = _summaryRows();
            var sig = BuildSummarySignature(rows);
            if (columnsChanged || !State.HasAppliedSummaryRows || !string.Equals(State.AppliedSummarySignature, sig, StringComparison.Ordinal))
            {
                control.SummaryRows.Clear();
                foreach (var row in rows)
                {
                    control.SummaryRows.Add(row);
                }
                State.AppliedSummarySignature = sig;
                State.HasAppliedSummaryRows = true;
            }
        }
        else if (State.HasAppliedSummaryRows)
        {
            control.SummaryRows.Clear();
            State.AppliedSummarySignature = null;
            State.HasAppliedSummaryRows = false;
        }
    }

    private static string BuildSummarySignature(IReadOnlyList<DataGridSummaryRow> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            sb.Append('[');
            foreach (var cell in row.Cells)
            {
                sb.Append(cell.Column)
                  .Append('|')
                  .Append(cell.Text)
                  .Append('|')
                  .Append((int)cell.Aggregate)
                  .Append('|')
                  .Append(cell.StringFormat)
                  .Append('|')
                  .Append(cell.Bold ? '1' : '0')
                  .Append('|')
                  .Append((int)cell.Alignment)
                  .Append(';');
            }
            sb.Append(']');
        }
        return sb.ToString();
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
        col.Highlight = null;

        col.CellTemplate = new DataTemplate(() =>
        {
            var label = new Microsoft.Maui.Controls.Label
            {
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                VerticalTextAlignment = TextAlignment.Center,
                FontSize = control.Dense ? 12 : 13,
                LineBreakMode = col.Wrap ? LineBreakMode.WordWrap : LineBreakMode.TailTruncation,
                Padding = control.Dense ? new Thickness(12, 8) : new Thickness(16, 12),
                MaxLines = col.MaxLines > 0 ? col.MaxLines : (col.Wrap ? -1 : 1)
            };

            void Bind()
            {
                if (label.BindingContext is not T typed)
                {
                    label.Text = string.Empty;
                    label.BackgroundColor = Colors.Transparent;
                    label.FontAttributes = FontAttributes.None;
                    label.TextColor = BrandTheme.TextSecondary;
                    return;
                }

                var raw = col.ValueGetter!(typed);
                label.Text = FormatCellValue(col, raw);
                label.HorizontalTextAlignment = col.Alignment == DataGridCellAlignment.Auto
                    ? (IsNumericValue(raw) ? TextAlignment.End : TextAlignment.Start)
                    : ResolveInitialAlignment(col.Alignment);

                var style = cellStyle?.Invoke(typed) ?? highlight;
                label.TextColor = style?.TextColor ?? (IsNumericValue(raw) ? BrandTheme.TextPrimary : BrandTheme.TextSecondary);
                label.FontAttributes = style?.FontAttributes ?? FontAttributes.None;
                label.BackgroundColor = style?.BackgroundColor
                    ?? (style?.Fill is { } fill ? fill.WithAlpha((float)(style.FillOpacity ?? 0.25)) : Colors.Transparent);
            }

            label.BindingContextChanged += (_, _) => Bind();
            Bind();
            return label;
        });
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
