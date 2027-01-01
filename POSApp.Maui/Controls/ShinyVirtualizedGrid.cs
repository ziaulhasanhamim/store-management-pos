using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using ShinyGridControl = Shiny.Maui.Controls.VirtualizedGrid.VirtualizedGrid;

namespace POSApp.Maui.Controls;

public sealed class ShinyVirtualizedGridState
{
    public string? AppliedEmptyText { get; set; }
    public bool AppliedIsDark { get; set; }
    public bool AppliedHasCustomEmptyView { get; set; }
    public Func<VisualNode>? EmptyViewFactory { get; set; }
    public DataTemplate? EmptyTemplate { get; set; }
}

/// <summary>
/// MauiReactor <see cref="Component{TState}"/> composing the scaffolded <see cref="VirtualizedGrid"/>
/// (<c>implementItemTemplate: true</c>). Cell rendering, recycling state reset, and live in-place
/// diffing are handled directly by MauiReactor's built-in <c>CustomDataTemplate</c>.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed partial class ShinyVirtualizedGrid<T> : Component<ShinyVirtualizedGridState> where T : class
{
    private Func<T, VisualNode>? _renderItem;

    [Prop] private IReadOnlyList<T> _itemsSource = [];
    [Prop] private int _columnCount = 1;
    [Prop] private double _itemSpacing;
    [Prop] private Thickness _cellPadding = Thickness.Zero;
    [Prop] private string? _emptyText;
    [Prop] private Func<VisualNode>? _emptyView;
    [Prop] private Action<T>? _onItemSelected;

    public ShinyVirtualizedGrid<T> CellPadding(double horizontal, double vertical)
    {
        _cellPadding = new Thickness(horizontal, vertical);
        return this;
    }

    public ShinyVirtualizedGrid<T> RenderItem(Func<T, VisualNode> renderItem, string? renderKey = null)
    {
        _ = renderKey; // Kept for call-site compatibility; CustomDataTemplate diffs live cells automatically.
        _renderItem = renderItem;
        return this;
    }

    public override VisualNode Render()
    {
        var emptyTemplate = ResolveEmptyTemplate();

        var grid = new VirtualizedGrid()
            .ColumnCount(Math.Max(1, _columnCount))
            .ItemSpacing(_itemSpacing)
            .CellPadding(_cellPadding)
            .ItemsSource(_itemsSource, RenderCell)
            .Set(ShinyGridControl.EmptyViewTemplateProperty, emptyTemplate);

        if (_onItemSelected is { } onSelected)
        {
            grid.OnItemSelected(e =>
            {
                if (e.Item is T item)
                {
                    onSelected(item);
                }
            });
        }

        return grid;
    }

    private VisualNode RenderCell(T item)
    {
        var node = _renderItem?.Invoke(item) ?? BoxView();
        if (_onItemSelected is null)
        {
            return node;
        }

        return ContentView(ApplyHandCursor, node).HFill().VFill();
    }

    private DataTemplate? ResolveEmptyTemplate()
    {
        if (_emptyView is { } factory)
        {
            State.EmptyViewFactory = factory;
            if (!State.AppliedHasCustomEmptyView)
            {
                State.AppliedHasCustomEmptyView = true;
                State.AppliedEmptyText = null;
                State.EmptyTemplate = new DataTemplate(() =>
                {
                    var activeFactory = State.EmptyViewFactory;
                    return activeFactory is null ? null : TemplateHost.Create(activeFactory()).NativeElement;
                });
            }

            return State.EmptyTemplate;
        }

        State.EmptyViewFactory = null;
        var isDark = BrandTheme.IsDark;
        if (State.AppliedHasCustomEmptyView
            || State.AppliedIsDark != isDark
            || !string.Equals(State.AppliedEmptyText, _emptyText, StringComparison.Ordinal))
        {
            State.AppliedHasCustomEmptyView = false;
            State.AppliedIsDark = isDark;
            State.AppliedEmptyText = _emptyText;
            var emptyText = _emptyText;
            var emptyColor = BrandTheme.TextMuted;
            State.EmptyTemplate = string.IsNullOrWhiteSpace(emptyText)
                ? null
                : new DataTemplate(() => new Microsoft.Maui.Controls.Label
                {
                    Text = emptyText,
                    FontSize = 13,
                    TextColor = emptyColor,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center,
                    Padding = new Thickness(24)
                });
        }

        return State.EmptyTemplate;
    }

    private static void ApplyHandCursor(Microsoft.Maui.Controls.ContentView? host)
    {
        if (host is null)
        {
            return;
        }

        host.HandlerChanged -= OnHostHandlerChanged;
        host.HandlerChanged += OnHostHandlerChanged;
        SetHandCursor(host);
    }

    private static void OnHostHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is Microsoft.Maui.Controls.ContentView host)
        {
            SetHandCursor(host);
        }
    }

    private static void SetHandCursor(Microsoft.Maui.Controls.ContentView host)
    {
        if (host.Handler?.PlatformView is Microsoft.Maui.Platform.Skia.SkiaView skiaView)
        {
            skiaView.Cursor = Microsoft.Maui.Platform.Skia.SkiaCursor.Hand;
        }
    }
}
