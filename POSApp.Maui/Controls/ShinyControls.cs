using MauiReactor;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.DataGrid;
using ShinyDataGridControl = Shiny.Maui.Controls.DataGrid.DataGrid;
using ShinyProgressBarControl = Shiny.Maui.Controls.ProgressBar;

namespace POSApp.Maui.Controls;

// ─────────────────────────────────────────────────────────────────────────────
// Layer 1: Direct MauiReactor wrappers over Shiny.Maui.Controls.
// Controls needing custom composition/templates are wrapped by Layer 2 Components:
//   ShinyDataGrid.cs        (wraps DataGrid)
//   ShinyVirtualizedGrid.cs (wraps VirtualizedGrid with implementItemTemplate: true)
//   ShinyTextEntry.cs       (wraps TextEntry)
// ─────────────────────────────────────────────────────────────────────────────

[Scaffold(typeof(Shiny.Maui.Controls.ShinyButton))]
partial class ShinyButton { }

[Scaffold(typeof(Shiny.Maui.Controls.TextEntry))]
partial class TextEntry { }

[Scaffold(typeof(Shiny.Maui.Controls.PillView))]
partial class PillView { }

[Scaffold(typeof(Shiny.Maui.Controls.Avatar))]
partial class Avatar { }

[Scaffold(typeof(Shiny.Maui.Controls.ButtonGroup))]
partial class ButtonGroup
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        base.OnAddChild(widget, childControl);
        ReapplySelectionVisuals();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        ReapplySelectionVisuals();
    }

    private void ReapplySelectionVisuals()
    {
        if (NativeControl is not { } bg
            || bg.SelectionMode != Shiny.Maui.Controls.ButtonGroupSelectionMode.Single)
        {
            return;
        }

        var target = bg.SelectedIndex;
        if (target < 0 || bg.Segments.Count == 0)
        {
            return;
        }

        for (var i = 0; i < bg.Segments.Count; i++)
        {
            if (bg.Segments[i] is Shiny.Maui.Controls.ShinyButton btn)
            {
                var desired = i == target ? bg.SelectedAppearance : bg.UnselectedAppearance;
                if (btn.Appearance != desired)
                {
                    btn.Appearance = desired;
                }
            }
        }
    }
}

[Scaffold(typeof(Shiny.Maui.Controls.Gauge))]
partial class Gauge { }

[Scaffold(typeof(Shiny.Maui.Controls.ShinyFlexLayout))]
partial class ShinyFlexLayout { }

[Scaffold(typeof(Shiny.Maui.Controls.Barcodes.BarcodeView))]
partial class BarcodeView { }

[Scaffold(typeof(Shiny.Maui.Controls.Barcodes.QRCodeView))]
partial class QRCodeView { }

[Scaffold(typeof(Shiny.Maui.Controls.Collections.CollectionControlBase), implementItemTemplate: true)]
public abstract partial class CollectionControlBase { }

[Scaffold(typeof(Shiny.Maui.Controls.VirtualizedGrid.VirtualizedGrid))]
public partial class VirtualizedGrid { }

// BadgeView, Expander, and SkeletonView inherit from Microsoft.Maui.Controls.Grid (not ContentView),
// yet declare [ContentProperty("Content")]. MauiReactor's scaffolded Grid<T>.OnAddChild would add
// children to Grid.Children instead of setting Content — these overrides route the child to Content.

[Scaffold(typeof(Shiny.Maui.Controls.BadgeView))]
partial class BadgeView
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
            NativeControl.Content = view;
        else
            base.OnAddChild(widget, childControl);
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
            NativeControl.Content = null;
        else
            base.OnRemoveChild(widget, childControl);
    }
}

[Scaffold(typeof(Shiny.Maui.Controls.Expander))]
partial class Expander
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
            NativeControl.Content = view;
        else
            base.OnAddChild(widget, childControl);
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
            NativeControl.Content = null;
        else
            base.OnRemoveChild(widget, childControl);
    }
}

[Scaffold(typeof(Shiny.Maui.Controls.SkeletonView))]
partial class SkeletonView
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
            NativeControl.Content = view;
        else
            base.OnAddChild(widget, childControl);
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
            NativeControl.Content = null;
        else
            base.OnRemoveChild(widget, childControl);
    }
}

// DataGrid and ProgressBar cannot use [Scaffold] in Reactor.Maui 5.0.0-beta.3 because their
// EventHandler<object>/EventHandler<bool>/EventHandler<double> events trigger CS1001 in ScaffoldGenerator.
// These direct wrappers expose only raw BindableProperty setters.

public sealed class DataGrid : ContentView<ShinyDataGridControl>
{
    public DataGrid(Action<ShinyDataGridControl?>? componentRefAction = null) : base(componentRefAction) { }

    public DataGrid ItemsSource(object? items) { this.Set(ShinyDataGridControl.ItemsSourceProperty, items); return this; }
    public DataGrid SortMode(DataGridSortMode mode) { this.Set(ShinyDataGridControl.SortModeProperty, mode); return this; }
    public DataGrid FilterMode(DataGridFilterMode mode) { this.Set(ShinyDataGridControl.FilterModeProperty, mode); return this; }
    public DataGrid SelectionMode(DataGridSelectionMode mode) { this.Set(ShinyDataGridControl.SelectionModeProperty, mode); return this; }
    public DataGrid Striped(bool striped) { this.Set(ShinyDataGridControl.StripedProperty, striped); return this; }
    public DataGrid Bordered(bool bordered) { this.Set(ShinyDataGridControl.BorderedProperty, bordered); return this; }
    public DataGrid Dense(bool dense) { this.Set(ShinyDataGridControl.DenseProperty, dense); return this; }
    public DataGrid HorizontalScroll(bool horizontalScroll) { this.Set(ShinyDataGridControl.HorizontalScrollProperty, horizontalScroll); return this; }
    public DataGrid FrozenColumns(int count) { this.Set(ShinyDataGridControl.FrozenColumnsProperty, count); return this; }
    public DataGrid PageSize(int size) { this.Set(ShinyDataGridControl.PageSizeProperty, size); return this; }
    public DataGrid RowHeight(double height) { this.Set(ShinyDataGridControl.RowHeightProperty, height); return this; }
    public DataGrid IsLoading(bool loading) { this.Set(ShinyDataGridControl.IsLoadingProperty, loading); return this; }
    public DataGrid EmptyText(string text) { this.Set(ShinyDataGridControl.EmptyTextProperty, text); return this; }
}

public sealed class ShinyProgressBar : ContentView<ShinyProgressBarControl>
{
    public ShinyProgressBar(Action<ShinyProgressBarControl?>? componentRefAction = null) : base(componentRefAction) { }

    public ShinyProgressBar Value(double value) { this.Set(ShinyProgressBarControl.ValueProperty, value); return this; }
    public ShinyProgressBar Minimum(double value) { this.Set(ShinyProgressBarControl.MinimumProperty, value); return this; }
    public ShinyProgressBar Maximum(double value) { this.Set(ShinyProgressBarControl.MaximumProperty, value); return this; }
    public ShinyProgressBar TrackHeight(double value) { this.Set(ShinyProgressBarControl.TrackHeightProperty, value); return this; }
    public ShinyProgressBar CornerRadius(double value) { this.Set(ShinyProgressBarControl.CornerRadiusProperty, value); return this; }
    public ShinyProgressBar UseGradient(bool value) { this.Set(ShinyProgressBarControl.UseGradientProperty, value); return this; }
    public ShinyProgressBar IsIndeterminate(bool value) { this.Set(ShinyProgressBarControl.IsIndeterminateProperty, value); return this; }
    public ShinyProgressBar PulseEnabled(bool value) { this.Set(ShinyProgressBarControl.PulseEnabledProperty, value); return this; }
    public ShinyProgressBar BarColor(Color color) { this.Set(ShinyProgressBarControl.BarColorProperty, color); return this; }
    public ShinyProgressBar TrackColor(Color color) { this.Set(ShinyProgressBarControl.TrackColorProperty, color); return this; }
    public ShinyProgressBar GradientStartColor(Color color) { this.Set(ShinyProgressBarControl.GradientStartColorProperty, color); return this; }
    public ShinyProgressBar GradientEndColor(Color color) { this.Set(ShinyProgressBarControl.GradientEndColorProperty, color); return this; }
}
