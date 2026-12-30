using MauiReactor;
using Microsoft.Maui.Graphics;
using Shiny.Maui.Controls.DataGrid;
using ShinyDataGridControl = Shiny.Maui.Controls.DataGrid.DataGrid;
using ShinyProgressBarControl = Shiny.Maui.Controls.ProgressBar;

namespace POSApp.Maui.Controls;

// ─────────────────────────────────────────────────────────────────────────────
// Layer 1: Bare direct MauiReactor wrappers over Shiny.Maui.Controls.
// Zero app-specific customization lives here — any control needing templates,
// bindings, layout fixes, or event logic is wrapped by a Layer 2 Component:
//   ShinyDataGrid.cs       (wraps DataGrid)
//   ShinyVirtualizedGrid.cs (wraps VirtualizedGrid)
//   ShinyProgressBar.cs    (wraps ProgressBar)
//   ShinyTextEntry.cs      (wraps TextEntry)
// ─────────────────────────────────────────────────────────────────────────────

[Scaffold(typeof(Shiny.Maui.Controls.ShinyButton))]
partial class ShinyButton { }

[Scaffold(typeof(Shiny.Maui.Controls.TextEntry))]
partial class TextEntry { }

// Note: AutoCompleteEntry exposes EventHandler<object?> which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3.

[Scaffold(typeof(Shiny.Maui.Controls.PillView))]
partial class PillView { }

[Scaffold(typeof(Shiny.Maui.Controls.Avatar))]
partial class Avatar { }

[Scaffold(typeof(Shiny.Maui.Controls.ChipGroup))]
partial class ChipGroup { }

[Scaffold(typeof(Shiny.Maui.Controls.ButtonGroup))]
partial class ButtonGroup { }

[Scaffold(typeof(Shiny.Maui.Controls.Gauge))]
partial class Gauge { }

[Scaffold(typeof(Shiny.Maui.Controls.ProgressLine))]
partial class ProgressLine { }

[Scaffold(typeof(Shiny.Maui.Controls.ShinyFlexLayout))]
partial class ShinyFlexLayout { }

[Scaffold(typeof(Shiny.Maui.Controls.FrostedGlassView))]
partial class FrostedGlassView { }

[Scaffold(typeof(Shiny.Maui.Controls.FloatingPanel.FloatingPanel))]
partial class FloatingPanel { }

[Scaffold(typeof(Shiny.Maui.Controls.FloatingPanel.OverlayHost))]
partial class OverlayHost { }

[Scaffold(typeof(Shiny.Maui.Controls.SecurityPin))]
partial class SecurityPin { }

[Scaffold(typeof(Shiny.Maui.Controls.Barcodes.BarcodeView))]
partial class BarcodeView { }

[Scaffold(typeof(Shiny.Maui.Controls.Barcodes.QRCodeView))]
partial class QRCodeView { }

[Scaffold(typeof(Shiny.Maui.Controls.Camera.CameraView))]
partial class CameraView { }

[Scaffold(typeof(Shiny.Maui.Controls.Collections.CollectionControlBase))]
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
// These are minimal, uncustomized direct wrappers exposing only raw BindableProperty setters.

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

public sealed class ProgressBar : ContentView<ShinyProgressBarControl>
{
    public ProgressBar(Action<ShinyProgressBarControl?>? componentRefAction = null) : base(componentRefAction) { }

    public ProgressBar Value(double value) { this.Set(ShinyProgressBarControl.ValueProperty, value); return this; }
    public ProgressBar Minimum(double value) { this.Set(ShinyProgressBarControl.MinimumProperty, value); return this; }
    public ProgressBar Maximum(double value) { this.Set(ShinyProgressBarControl.MaximumProperty, value); return this; }
    public ProgressBar TrackHeight(double value) { this.Set(ShinyProgressBarControl.TrackHeightProperty, value); return this; }
    public ProgressBar CornerRadius(double value) { this.Set(ShinyProgressBarControl.CornerRadiusProperty, value); return this; }
    public ProgressBar UseGradient(bool value) { this.Set(ShinyProgressBarControl.UseGradientProperty, value); return this; }
    public ProgressBar IsIndeterminate(bool value) { this.Set(ShinyProgressBarControl.IsIndeterminateProperty, value); return this; }
    public ProgressBar PulseEnabled(bool value) { this.Set(ShinyProgressBarControl.PulseEnabledProperty, value); return this; }
    public ProgressBar BarColor(Color color) { this.Set(ShinyProgressBarControl.BarColorProperty, color); return this; }
    public ProgressBar TrackColor(Color color) { this.Set(ShinyProgressBarControl.TrackColorProperty, color); return this; }
    public ProgressBar GradientStartColor(Color color) { this.Set(ShinyProgressBarControl.GradientStartColorProperty, color); return this; }
    public ProgressBar GradientEndColor(Color color) { this.Set(ShinyProgressBarControl.GradientEndColorProperty, color); return this; }
}
