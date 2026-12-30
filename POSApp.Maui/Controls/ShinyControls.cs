using MauiReactor;

namespace POSApp.Maui.Controls;

[Scaffold(typeof(Shiny.Maui.Controls.ShinyButton))]
partial class ShinyButton { }

[Scaffold(typeof(Shiny.Maui.Controls.TextEntry))]
partial class TextEntry
{
    protected override void OnMount()
    {
        base.OnMount();
        NormalizeSkiaLayout();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        NormalizeSkiaLayout();
    }

    private void NormalizeSkiaLayout()
    {
        if (NativeControl is null)
        {
            return;
        }

        if (NativeControl.Content is not Microsoft.Maui.Controls.Grid outerGrid
            || outerGrid.Children.Count == 0
            || outerGrid.Children[0] is not Microsoft.Maui.Controls.Border border)
        {
            return;
        }

        var isClassic = NativeControl.Variant == Shiny.Maui.Controls.TextEntryVariant.Classic;

        if (isClassic
            && border.Content is Microsoft.Maui.Controls.Grid innerGrid
            && innerGrid.Children.Count > 2
            && innerGrid.Children[2] is Microsoft.Maui.Controls.Grid entryHost
            && entryHost.Padding != Microsoft.Maui.Thickness.Zero)
        {
            entryHost.Padding = Microsoft.Maui.Thickness.Zero;
        }

        if (NativeControl.HeightRequest > 0 && NativeControl.HeightRequest < 40)
        {
            NativeControl.HeightRequest = 40;
        }

        if (outerGrid.RowDefinitions.Count > 0)
        {
            var shouldBoundRow = NativeControl.HeightRequest > 0
                && string.IsNullOrEmpty(NativeControl.HintText)
                && !NativeControl.ShowCharacterCount
                && isClassic;

            if (shouldBoundRow)
            {
                if (!outerGrid.RowDefinitions[0].Height.IsStar)
                {
                    outerGrid.RowDefinitions[0].Height = Microsoft.Maui.GridLength.Star;
                }

                if (border.MinimumHeightRequest != 0)
                {
                    border.MinimumHeightRequest = 0;
                }
            }
            else if (!outerGrid.RowDefinitions[0].Height.IsAuto)
            {
                outerGrid.RowDefinitions[0].Height = Microsoft.Maui.GridLength.Auto;
            }
        }
    }
}

// Note: AutoCompleteEntry exposes EventHandler<object?> which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3;
// add a custom wrapper once autocomplete screens are implemented.

[Scaffold(typeof(Shiny.Maui.Controls.PillView))]
partial class PillView { }

[Scaffold(typeof(Shiny.Maui.Controls.BadgeView))]
partial class BadgeView
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
        {
            NativeControl.Content = view;
        }
        else
        {
            base.OnAddChild(widget, childControl);
        }
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
        {
            NativeControl.Content = null;
        }
        else
        {
            base.OnRemoveChild(widget, childControl);
        }
    }
}

[Scaffold(typeof(Shiny.Maui.Controls.Avatar))]
partial class Avatar { }

[Scaffold(typeof(Shiny.Maui.Controls.ChipGroup))]
partial class ChipGroup { }

[Scaffold(typeof(Shiny.Maui.Controls.ButtonGroup))]
partial class ButtonGroup { }

// Note: VirtualizedGrid is scaffolded via [Scaffold] in ShinyDataControls.cs; DataGrid uses this.Set(...) directly because EventHandler<object>/EventHandler<bool> trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3.

[Scaffold(typeof(Shiny.Maui.Controls.Expander))]
partial class Expander
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
        {
            NativeControl.Content = view;
        }
        else
        {
            base.OnAddChild(widget, childControl);
        }
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
        {
            NativeControl.Content = null;
        }
        else
        {
            base.OnRemoveChild(widget, childControl);
        }
    }
}

[Scaffold(typeof(Shiny.Maui.Controls.Gauge))]
partial class Gauge { }

[Scaffold(typeof(Shiny.Maui.Controls.SkeletonView))]
partial class SkeletonView
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
        {
            NativeControl.Content = view;
        }
        else
        {
            base.OnAddChild(widget, childControl);
        }
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
        {
            NativeControl.Content = null;
        }
        else
        {
            base.OnRemoveChild(widget, childControl);
        }
    }
}

// Note: ProgressBar exposes EventHandler<double> which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3;
// wrapped manually as ShinyProgressBar in ShinyDataControls.cs.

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
