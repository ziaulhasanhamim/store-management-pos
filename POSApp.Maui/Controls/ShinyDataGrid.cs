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
/// Typed wrapper over <see cref="NativeDataGrid"/> using MauiReactor <c>this.Set(...)</c> BindableProperty
/// setters (DataGrid exposes EventHandler&lt;object&gt;/EventHandler&lt;bool&gt; which trip
/// MauiReactor.ScaffoldGenerator 5.0.0-beta.3), guarded <c>ColumnsKey</c> updates, and declarative
/// <see cref="TemplateHost"/> ValueGetter + CellStyle cell rendering.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed class ShinyDataGrid<T> : ContentView<NativeDataGrid> where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public string? AppliedColumnsKey;
        public Action<T?>? OnSelected;
        public Action<IReadOnlyList<T>>? OnSelectionChanged;
    }

    private static readonly ConditionalWeakTable<NativeDataGrid, GridBag> Bags = new();

    private string _columnsKey = string.Empty;
    private Func<IReadOnlyList<DataGridColumn>>? _buildColumns;
    private Func<IReadOnlyList<DataGridSummaryRow>>? _buildSummaryRows;
    private Action<T?>? _onItemSelected;
    private Action<IReadOnlyList<T>>? _onSelectionChanged;

    public ShinyDataGrid()
    {
        this.Set(NativeDataGrid.SortModeProperty, DataGridSortMode.Single);
        this.Set(NativeDataGrid.FilterModeProperty, DataGridFilterMode.Menu);
        this.Set(NativeDataGrid.SelectionModeProperty, DataGridSelectionMode.Single);
        this.Set(NativeDataGrid.StripedProperty, true);
        this.Set(NativeDataGrid.BorderedProperty, true);
        this.Set(NativeDataGrid.EmptyTextProperty, "No records found");
    }

    public ShinyDataGrid<T> ItemsSource(IReadOnlyList<T> items)
    {
        this.Set(NativeDataGrid.ItemsSourceProperty, items);
        return this;
    }

    public ShinyDataGrid<T> SortMode(DataGridSortMode mode)
    {
        this.Set(NativeDataGrid.SortModeProperty, mode);
        return this;
    }

    public ShinyDataGrid<T> FilterMode(DataGridFilterMode mode)
    {
        this.Set(NativeDataGrid.FilterModeProperty, mode);
        return this;
    }

    public ShinyDataGrid<T> SelectionMode(DataGridSelectionMode mode)
    {
        this.Set(NativeDataGrid.SelectionModeProperty, mode);
        return this;
    }

    public ShinyDataGrid<T> Striped(bool striped)
    {
        this.Set(NativeDataGrid.StripedProperty, striped);
        return this;
    }

    public ShinyDataGrid<T> Bordered(bool bordered)
    {
        this.Set(NativeDataGrid.BorderedProperty, bordered);
        return this;
    }

    public ShinyDataGrid<T> Dense(bool dense)
    {
        this.Set(NativeDataGrid.DenseProperty, dense);
        return this;
    }

    public ShinyDataGrid<T> HorizontalScroll(bool horizontalScroll)
    {
        this.Set(NativeDataGrid.HorizontalScrollProperty, horizontalScroll);
        return this;
    }

    public ShinyDataGrid<T> FrozenColumns(int count)
    {
        this.Set(NativeDataGrid.FrozenColumnsProperty, Math.Max(0, count));
        return this;
    }

    public ShinyDataGrid<T> PageSize(int size)
    {
        this.Set(NativeDataGrid.PageSizeProperty, Math.Max(0, size));
        return this;
    }

    public ShinyDataGrid<T> RowHeight(double height)
    {
        if (height > 0) this.Set(NativeDataGrid.RowHeightProperty, height);
        return this;
    }

    public ShinyDataGrid<T> IsLoading(bool loading)
    {
        this.Set(NativeDataGrid.IsLoadingProperty, loading);
        return this;
    }

    public ShinyDataGrid<T> EmptyText(string text)
    {
        this.Set(NativeDataGrid.EmptyTextProperty, text);
        return this;
    }

    public ShinyDataGrid<T> Columns(string columnsKey, Func<IReadOnlyList<DataGridColumn>> buildColumns)
    {
        _columnsKey = columnsKey;
        _buildColumns = buildColumns;
        return this;
    }

    public ShinyDataGrid<T> SummaryRows(Func<IReadOnlyList<DataGridSummaryRow>> buildSummaryRows)
    {
        _buildSummaryRows = buildSummaryRows;
        return this;
    }

    public ShinyDataGrid<T> OnItemSelected(Action<T?> handler)
    {
        _onItemSelected = handler;
        return this;
    }

    public ShinyDataGrid<T> OnSelectionChanged(Action<IReadOnlyList<T>> handler)
    {
        _onSelectionChanged = handler;
        return this;
    }

    protected override void OnMount()
    {
        base.OnMount();
        SyncCustom();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        SyncCustom();
    }

    protected override void OnUnmount()
    {
        if (NativeControl is { } native && Bags.TryGetValue(native, out var bag))
        {
            native.SelectionChanged -= OnNativeSelectionChanged;
            bag.Initialized = false;
            bag.OnSelected = null;
            bag.OnSelectionChanged = null;
        }
        base.OnUnmount();
    }

    private void SyncCustom()
    {
        var native = NativeControl;
        if (native is null) return;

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
            if (bag.OnSelected is { } onSelected)
            {
                onSelected(e.SelectedItems.OfType<T>().FirstOrDefault());
            }
            return;
        }

        var items = e.SelectedItems.OfType<T>().ToList();
        bag.OnSelected?.Invoke(items.FirstOrDefault());
        bag.OnSelectionChanged(items);
    }

    private static readonly Color DarkDefaultCellText = Color.FromArgb("#CBD5E1");
    private static readonly Color LightDefaultCellText = Color.FromArgb("#475569");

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
                if (!string.IsNullOrEmpty(col.NullText))
                {
                    return col.NullText;
                }
                return formatter(null) ?? string.Empty;
            }

            var formatted = formatter(value);
            if (string.IsNullOrEmpty(formatted))
            {
                return col.NullText ?? string.Empty;
            }
            return WrapPrefixSuffix(col, formatted);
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

        if (string.IsNullOrEmpty(text))
        {
            return col.NullText ?? string.Empty;
        }

        return WrapPrefixSuffix(col, text);
    }

    private static string WrapPrefixSuffix(DataGridColumn col, string text)
    {
        if (string.IsNullOrEmpty(col.Prefix) && string.IsNullOrEmpty(col.Suffix))
        {
            return text;
        }
        return string.Concat(col.Prefix ?? string.Empty, text, col.Suffix ?? string.Empty);
    }

    private static TextAlignment ResolveInitialAlignment(DataGridCellAlignment alignment) => alignment switch
    {
        DataGridCellAlignment.Center => TextAlignment.Center,
        DataGridCellAlignment.End => TextAlignment.End,
        _ => TextAlignment.Start
    };

    private static bool IsNumericValue(object? value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
}
