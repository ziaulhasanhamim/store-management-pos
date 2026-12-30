using System.Globalization;
using System.Runtime.CompilerServices;
using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.Collections;
using Shiny.Maui.Controls.DataGrid;
using NativeDataGrid = Shiny.Maui.Controls.DataGrid.DataGrid;
using NativeProgressBar = Shiny.Maui.Controls.ProgressBar;
using NativeVirtualizedGrid = Shiny.Maui.Controls.VirtualizedGrid.VirtualizedGrid;

namespace POSApp.Maui.Controls;

/// <summary>
/// Shared helper creating recycled MAUI cell hosts powered by MauiReactor's public
/// <see cref="TemplateHost.Create(VisualNode)"/> API.
/// </summary>
file static class TemplateHostCells
{
    private static readonly ConditionalWeakTable<Microsoft.Maui.Controls.ContentView, Action> RefreshHolders = new();

    public static Microsoft.Maui.Controls.ContentView CreateCell<T>(
        Func<T, VisualNode?> renderItem,
        Action<Microsoft.Maui.Controls.ContentView>? onCreated = null,
        List<WeakReference<Action>>? liveRefresh = null) where T : class
    {
        var host = new Microsoft.Maui.Controls.ContentView
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        onCreated?.Invoke(host);

        TemplateHost? currentHost = null;
        object? lastBoundItem = null;

        void Bind(bool force)
        {
            var ctx = host.BindingContext;
            if (ctx is null)
            {
                lastBoundItem = null;
                currentHost?.Stop();
                currentHost = null;
                host.Content = null;
                return;
            }

            if (ctx is not T item)
            {
                return;
            }

            if (!force && ReferenceEquals(item, lastBoundItem))
            {
                return;
            }

            lastBoundItem = item;
            currentHost?.Stop();
            currentHost = null;

            var node = renderItem(item);
            if (node is null)
            {
                host.Content = null;
                return;
            }

            var created = (TemplateHost)TemplateHost.Create(node);
            currentHost = created;
            host.Content = created.NativeElement as Microsoft.Maui.Controls.View;
        }

        host.BindingContextChanged += (_, _) => Bind(force: false);

        if (liveRefresh is not null)
        {
            Action refresh = () => Bind(force: true);
            RefreshHolders.AddOrUpdate(host, refresh);
            liveRefresh.Add(new WeakReference<Action>(refresh));
        }

        Bind(force: false);
        return host;
    }

    public static void RefreshLiveCells(List<WeakReference<Action>> liveRefresh)
    {
        for (var i = liveRefresh.Count - 1; i >= 0; i--)
        {
            if (liveRefresh[i].TryGetTarget(out var refresh))
            {
                refresh();
            }
            else
            {
                liveRefresh.RemoveAt(i);
            }
        }
    }
}

/// <summary>
/// MauiReactor wrapper over <see cref="NativeVirtualizedGrid"/> with migration-safe state bags
/// and declarative <see cref="TemplateHost"/> recycled cell rendering.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed class ShinyVirtualizedGrid<T> : View<NativeVirtualizedGrid> where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public IReadOnlyList<T>? AppliedItems;
        public int AppliedColumnCount = -1;
        public double AppliedSpacing = -1;
        public Thickness AppliedPadding = new(-1);
        public string? AppliedEmptyText;
        public bool AppliedHasCustomEmptyView;
        public string? AppliedRenderKey;
        public Func<T, VisualNode>? RenderItem;
        public readonly List<WeakReference<Action>> LiveRefresh = [];
        public Action<T>? OnSelected;
    }

    private static readonly Color EmptyTextColor = Color.FromArgb("#94A3B8");
    private static readonly ConditionalWeakTable<NativeVirtualizedGrid, GridBag> Bags = new();

    private IReadOnlyList<T> _items = [];
    private int _columnCount = 1;
    private double _itemSpacing = 8;
    private Thickness _cellPadding = Thickness.Zero;
    private string? _emptyText;
    private Func<VisualNode>? _emptyView;
    private Func<T, VisualNode>? _renderItem;
    private string? _renderKey;
    private Action<T>? _onItemSelected;

    public ShinyVirtualizedGrid<T> ItemsSource(IReadOnlyList<T> items)
    {
        _items = items;
        return this;
    }

    public ShinyVirtualizedGrid<T> ColumnCount(int count)
    {
        _columnCount = Math.Max(1, count);
        return this;
    }

    public ShinyVirtualizedGrid<T> ItemSpacing(double spacing)
    {
        _itemSpacing = spacing;
        return this;
    }

    public ShinyVirtualizedGrid<T> CellPadding(Thickness padding)
    {
        _cellPadding = padding;
        return this;
    }

    public ShinyVirtualizedGrid<T> EmptyText(string text)
    {
        _emptyText = text;
        return this;
    }

    public ShinyVirtualizedGrid<T> EmptyView(Func<VisualNode> renderEmpty)
    {
        _emptyView = renderEmpty;
        return this;
    }

    public ShinyVirtualizedGrid<T> RenderItem(Func<T, VisualNode> renderItem, string? renderKey = null)
    {
        _renderItem = renderItem;
        _renderKey = renderKey;
        return this;
    }

    public ShinyVirtualizedGrid<T> OnItemSelected(Action<T> handler)
    {
        _onItemSelected = handler;
        return this;
    }

    protected override void OnMount()
    {
        base.OnMount();
        SyncNative();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        SyncNative();
    }

    protected override void OnUnmount()
    {
        if (NativeControl is { } native && Bags.TryGetValue(native, out var bag))
        {
            native.ItemSelected -= OnNativeItemSelected;
            bag.Initialized = false;
            bag.OnSelected = null;
            bag.RenderItem = null;
            bag.LiveRefresh.Clear();
        }
        base.OnUnmount();
    }

    private void SyncNative()
    {
        var native = NativeControl;
        if (native is null) return;

        var bag = Bags.GetOrCreateValue(native);
        bag.OnSelected = _onItemSelected;
        bag.RenderItem = _renderItem;

        if (!bag.Initialized)
        {
            bag.Initialized = true;
            native.ItemSelected += OnNativeItemSelected;

            native.ItemTemplate = new DataTemplate(() => TemplateHostCells.CreateCell<T>(
                item => bag.RenderItem?.Invoke(item),
                onCreated: container =>
                {
                    void ApplyCursor()
                    {
                        if (container.Handler?.PlatformView is Microsoft.Maui.Platform.Skia.SkiaView skiaView)
                        {
                            skiaView.Cursor = bag.OnSelected is not null
                                ? Microsoft.Maui.Platform.Skia.SkiaCursor.Hand
                                : Microsoft.Maui.Platform.Skia.SkiaCursor.Default;
                        }
                    }

                    container.HandlerChanged += (_, _) => ApplyCursor();
                    ApplyCursor();
                },
                liveRefresh: bag.LiveRefresh));
        }

        if (bag.AppliedColumnCount != _columnCount)
        {
            bag.AppliedColumnCount = _columnCount;
            native.ColumnCount = _columnCount;
        }

        if (Math.Abs(bag.AppliedSpacing - _itemSpacing) > 0.001)
        {
            bag.AppliedSpacing = _itemSpacing;
            native.ItemSpacing = _itemSpacing;
        }

        if (bag.AppliedPadding != _cellPadding)
        {
            bag.AppliedPadding = _cellPadding;
            native.CellPadding = _cellPadding;
        }

        var hasCustomEmpty = _emptyView is not null;
        if (hasCustomEmpty)
        {
            if (!bag.AppliedHasCustomEmptyView)
            {
                bag.AppliedHasCustomEmptyView = true;
                bag.AppliedEmptyText = null;
                var factory = _emptyView!;
                native.EmptyViewTemplate = new DataTemplate(() => TemplateHost.Create(factory()).NativeElement);
            }
        }
        else if (bag.AppliedHasCustomEmptyView || bag.AppliedEmptyText != _emptyText)
        {
            bag.AppliedHasCustomEmptyView = false;
            bag.AppliedEmptyText = _emptyText;
            var emptyText = _emptyText;
            native.EmptyViewTemplate = string.IsNullOrWhiteSpace(emptyText)
                ? null
                : new DataTemplate(() => TemplateHost.Create(
                    new MauiReactor.Label(emptyText)
                        .FontSize(13)
                        .TextColor(EmptyTextColor)
                        .HorizontalTextAlignment(TextAlignment.Center)
                        .VerticalTextAlignment(TextAlignment.Center)
                        .Padding(24)).NativeElement);
        }

        var effectiveRenderKey = $"{_renderKey}|{(int)(Microsoft.Maui.Controls.Application.Current?.RequestedTheme ?? AppTheme.Unspecified)}";
        if (!string.Equals(bag.AppliedRenderKey, effectiveRenderKey, StringComparison.Ordinal))
        {
            bag.AppliedRenderKey = effectiveRenderKey;
            TemplateHostCells.RefreshLiveCells(bag.LiveRefresh);
        }

        if (!ReferenceEquals(bag.AppliedItems, _items))
        {
            bag.AppliedItems = _items;
            native.ItemsSource = _items;
        }
    }

    private static void OnNativeItemSelected(object? sender, CollectionItemEventArgs e)
    {
        if (sender is NativeVirtualizedGrid native
            && Bags.TryGetValue(native, out var bag)
            && e.Item is T item)
        {
            bag.OnSelected?.Invoke(item);
        }
    }
}

/// <summary>
/// MauiReactor wrapper over <see cref="NativeDataGrid"/> with migration-safe state bags,
/// guarded <c>ColumnsKey</c> &amp; <c>ItemsSource</c> updates so user sorting survives React re-renders.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed class ShinyDataGrid<T> : ContentView<NativeDataGrid> where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public string? AppliedColumnsKey;
        public IReadOnlyList<T>? AppliedItems;
        public bool AppliedStriped;
        public bool AppliedBordered;
        public bool AppliedDense;
        public bool AppliedHorizontalScroll;
        public int AppliedFrozenColumns;
        public int AppliedPageSize;
        public double AppliedRowHeight;
        public bool AppliedIsLoading;
        public string? AppliedEmptyText;
        public DataGridSortMode AppliedSortMode;
        public DataGridFilterMode AppliedFilterMode;
        public DataGridSelectionMode AppliedSelectionMode;
        public Action<T?>? OnSelected;
        public Action<IReadOnlyList<T>>? OnSelectionChanged;
    }

    private static readonly ConditionalWeakTable<NativeDataGrid, GridBag> Bags = new();

    private IReadOnlyList<T> _items = [];
    private string _columnsKey = string.Empty;
    private Func<IReadOnlyList<DataGridColumn>>? _buildColumns;
    private Func<IReadOnlyList<DataGridSummaryRow>>? _buildSummaryRows;
    private DataGridSortMode _sortMode = DataGridSortMode.Single;
    private DataGridFilterMode _filterMode = DataGridFilterMode.Menu;
    private DataGridSelectionMode _selectionMode = DataGridSelectionMode.Single;
    private bool _striped = true;
    private bool _bordered = true;
    private bool _dense;
    private bool _horizontalScroll;
    private int _frozenColumns;
    private int _pageSize;
    private double _rowHeight;
    private bool _isLoading;
    private string _emptyText = "No records found";
    private Action<T?>? _onItemSelected;
    private Action<IReadOnlyList<T>>? _onSelectionChanged;

    public ShinyDataGrid<T> ItemsSource(IReadOnlyList<T> items)
    {
        _items = items;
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

    public ShinyDataGrid<T> SortMode(DataGridSortMode mode)
    {
        _sortMode = mode;
        return this;
    }

    public ShinyDataGrid<T> FilterMode(DataGridFilterMode mode)
    {
        _filterMode = mode;
        return this;
    }

    public ShinyDataGrid<T> SelectionMode(DataGridSelectionMode mode)
    {
        _selectionMode = mode;
        return this;
    }

    public ShinyDataGrid<T> Striped(bool striped)
    {
        _striped = striped;
        return this;
    }

    public ShinyDataGrid<T> Bordered(bool bordered)
    {
        _bordered = bordered;
        return this;
    }

    public ShinyDataGrid<T> Dense(bool dense)
    {
        _dense = dense;
        return this;
    }

    public ShinyDataGrid<T> HorizontalScroll(bool horizontalScroll)
    {
        _horizontalScroll = horizontalScroll;
        return this;
    }

    public ShinyDataGrid<T> FrozenColumns(int count)
    {
        _frozenColumns = Math.Max(0, count);
        return this;
    }

    public ShinyDataGrid<T> PageSize(int size)
    {
        _pageSize = Math.Max(0, size);
        return this;
    }

    public ShinyDataGrid<T> RowHeight(double height)
    {
        _rowHeight = height;
        return this;
    }

    public ShinyDataGrid<T> IsLoading(bool loading)
    {
        _isLoading = loading;
        return this;
    }

    public ShinyDataGrid<T> EmptyText(string text)
    {
        _emptyText = text;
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
        SyncNative();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        SyncNative();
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

    private void SyncNative()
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

        if (bag.AppliedSortMode != _sortMode)
        {
            bag.AppliedSortMode = _sortMode;
            native.SortMode = _sortMode;
        }

        if (bag.AppliedFilterMode != _filterMode)
        {
            bag.AppliedFilterMode = _filterMode;
            native.FilterMode = _filterMode;
        }

        if (bag.AppliedSelectionMode != _selectionMode)
        {
            bag.AppliedSelectionMode = _selectionMode;
            native.SelectionMode = _selectionMode;
        }

        if (bag.AppliedStriped != _striped)
        {
            bag.AppliedStriped = _striped;
            native.Striped = _striped;
        }

        if (bag.AppliedBordered != _bordered)
        {
            bag.AppliedBordered = _bordered;
            native.Bordered = _bordered;
        }

        if (bag.AppliedDense != _dense)
        {
            bag.AppliedDense = _dense;
            native.Dense = _dense;
        }

        if (bag.AppliedHorizontalScroll != _horizontalScroll)
        {
            bag.AppliedHorizontalScroll = _horizontalScroll;
            native.HorizontalScroll = _horizontalScroll;
        }

        if (bag.AppliedFrozenColumns != _frozenColumns)
        {
            bag.AppliedFrozenColumns = _frozenColumns;
            native.FrozenColumns = _frozenColumns;
        }

        if (bag.AppliedPageSize != _pageSize)
        {
            bag.AppliedPageSize = _pageSize;
            native.PageSize = _pageSize;
        }

        if (_rowHeight > 0 && Math.Abs(bag.AppliedRowHeight - _rowHeight) > 0.001)
        {
            bag.AppliedRowHeight = _rowHeight;
            native.RowHeight = _rowHeight;
        }

        if (bag.AppliedIsLoading != _isLoading)
        {
            bag.AppliedIsLoading = _isLoading;
            native.IsLoading = _isLoading;
        }

        if (bag.AppliedEmptyText != _emptyText)
        {
            bag.AppliedEmptyText = _emptyText;
            native.EmptyText = _emptyText;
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

        if (!ReferenceEquals(bag.AppliedItems, _items))
        {
            bag.AppliedItems = _items;
            native.ItemsSource = _items;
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

/// <summary>
/// Manual MauiReactor wrapper over <see cref="NativeProgressBar"/> (avoids ScaffoldGenerator EventHandler&lt;double&gt; bug).
/// </summary>
public sealed class ShinyProgressBar : ContentView<NativeProgressBar>
{
    private sealed class ProgressBag
    {
        public bool Initialized;
        public double AppliedValue;
        public double AppliedMinimum;
        public double AppliedMaximum;
        public double AppliedTrackHeight;
        public double AppliedCornerRadius;
        public bool AppliedUseGradient;
        public bool AppliedIsIndeterminate;
        public bool AppliedPulseEnabled;
        public Color? AppliedBarColor;
        public Color? AppliedTrackColor;
        public Color? AppliedGradientStartColor;
        public Color? AppliedGradientEndColor;
    }

    private static readonly ConditionalWeakTable<NativeProgressBar, ProgressBag> Bags = new();

    private double _value;
    private double _minimum;
    private double _maximum = 100;
    private double _trackHeight = 8;
    private double _cornerRadius = 4;
    private bool _useGradient;
    private bool _isIndeterminate;
    private bool _pulseEnabled;
    private Color? _barColor;
    private Color? _trackColor;
    private Color? _gradientStartColor;
    private Color? _gradientEndColor;

    public ShinyProgressBar Value(double value) { _value = value; return this; }
    public ShinyProgressBar Minimum(double value) { _minimum = value; return this; }
    public ShinyProgressBar Maximum(double value) { _maximum = value; return this; }
    public ShinyProgressBar TrackHeight(double value) { _trackHeight = value; return this; }
    public ShinyProgressBar CornerRadius(double value) { _cornerRadius = value; return this; }
    public ShinyProgressBar UseGradient(bool value) { _useGradient = value; return this; }
    public ShinyProgressBar IsIndeterminate(bool value) { _isIndeterminate = value; return this; }
    public ShinyProgressBar PulseEnabled(bool value) { _pulseEnabled = value; return this; }
    public ShinyProgressBar BarColor(Color color) { _barColor = color; return this; }
    public ShinyProgressBar TrackColor(Color color) { _trackColor = color; return this; }
    public ShinyProgressBar GradientStartColor(Color color) { _gradientStartColor = color; return this; }
    public ShinyProgressBar GradientEndColor(Color color) { _gradientEndColor = color; return this; }

    protected override void OnMount() { base.OnMount(); Sync(); }
    protected override void OnUpdate() { base.OnUpdate(); Sync(); }

    private void Sync()
    {
        var native = NativeControl;
        if (native is null) return;

        var bag = Bags.GetOrCreateValue(native);
        var force = !bag.Initialized;
        bag.Initialized = true;

        if (force || Math.Abs(bag.AppliedMinimum - _minimum) > 0.0001)
        {
            bag.AppliedMinimum = _minimum;
            native.Minimum = _minimum;
        }
        if (force || Math.Abs(bag.AppliedMaximum - _maximum) > 0.0001)
        {
            bag.AppliedMaximum = _maximum;
            native.Maximum = _maximum;
        }
        if (force || Math.Abs(bag.AppliedTrackHeight - _trackHeight) > 0.0001)
        {
            bag.AppliedTrackHeight = _trackHeight;
            native.TrackHeight = _trackHeight;
        }
        if (force || Math.Abs(bag.AppliedCornerRadius - _cornerRadius) > 0.0001)
        {
            bag.AppliedCornerRadius = _cornerRadius;
            native.CornerRadius = _cornerRadius;
        }
        if (force || bag.AppliedUseGradient != _useGradient)
        {
            bag.AppliedUseGradient = _useGradient;
            native.UseGradient = _useGradient;
        }
        if (force || bag.AppliedIsIndeterminate != _isIndeterminate)
        {
            bag.AppliedIsIndeterminate = _isIndeterminate;
            native.IsIndeterminate = _isIndeterminate;
        }
        if (force || bag.AppliedPulseEnabled != _pulseEnabled)
        {
            bag.AppliedPulseEnabled = _pulseEnabled;
            native.PulseEnabled = _pulseEnabled;
        }
        if (_barColor is not null && (force || !Equals(bag.AppliedBarColor, _barColor)))
        {
            bag.AppliedBarColor = _barColor;
            native.BarColor = _barColor;
        }
        if (_trackColor is not null && (force || !Equals(bag.AppliedTrackColor, _trackColor)))
        {
            bag.AppliedTrackColor = _trackColor;
            native.TrackColor = _trackColor;
        }
        if (_gradientStartColor is not null && (force || !Equals(bag.AppliedGradientStartColor, _gradientStartColor)))
        {
            bag.AppliedGradientStartColor = _gradientStartColor;
            native.GradientStartColor = _gradientStartColor;
        }
        if (_gradientEndColor is not null && (force || !Equals(bag.AppliedGradientEndColor, _gradientEndColor)))
        {
            bag.AppliedGradientEndColor = _gradientEndColor;
            native.GradientEndColor = _gradientEndColor;
        }
        if (force || Math.Abs(bag.AppliedValue - _value) > 0.0001)
        {
            bag.AppliedValue = _value;
            native.Value = _value;
        }
    }
}
