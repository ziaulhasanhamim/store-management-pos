using System.Runtime.CompilerServices;
using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.Collections;
using NativeVirtualizedGrid = Shiny.Maui.Controls.VirtualizedGrid.VirtualizedGrid;

namespace POSApp.Maui.Controls;

[Scaffold(typeof(Shiny.Maui.Controls.Collections.CollectionControlBase))]
public abstract partial class CollectionControlBase { }

[Scaffold(typeof(Shiny.Maui.Controls.VirtualizedGrid.VirtualizedGrid))]
public partial class VirtualizedGrid { }

/// <summary>
/// Typed <see cref="VirtualizedGrid"/> with declarative <see cref="TemplateHost"/> recycled cell rendering.
/// Standard properties/events are generated via <c>[Scaffold]</c>.
/// Always place inside a bounded-height slot (e.g. a Grid '*' row), never inside an outer ScrollView.
/// </summary>
public sealed class ShinyVirtualizedGrid<T> : VirtualizedGrid where T : class
{
    private sealed class GridBag
    {
        public bool Initialized;
        public string? AppliedEmptyText;
        public bool AppliedHasCustomEmptyView;
        public string? AppliedRenderKey;
        public Func<T, VisualNode>? RenderItem;
        public readonly List<WeakReference<Action>> LiveRefresh = [];
        public Action<T>? OnSelected;
    }

    private static readonly Color EmptyTextColor = Color.FromArgb("#94A3B8");
    private static readonly ConditionalWeakTable<NativeVirtualizedGrid, GridBag> Bags = new();

    private string? _emptyText;
    private Func<VisualNode>? _emptyView;
    private Func<T, VisualNode>? _renderItem;
    private string? _renderKey;
    private Action<T>? _onItemSelected;

    public ShinyVirtualizedGrid<T> ItemsSource(IReadOnlyList<T> items)
    {
        this.Set(NativeVirtualizedGrid.ItemsSourceProperty, items);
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
            native.ItemSelected -= OnNativeItemSelected;
            bag.Initialized = false;
            bag.OnSelected = null;
            bag.RenderItem = null;
            bag.LiveRefresh.Clear();
        }
        base.OnUnmount();
    }

    private void SyncCustom()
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
