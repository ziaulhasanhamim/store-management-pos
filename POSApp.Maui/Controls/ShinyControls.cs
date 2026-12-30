using MauiReactor;

namespace POSApp.Maui.Controls;

// Controls with custom lifecycle overrides, layout normalization, or manual wrappers live in their own files:
//   TextEntry.cs, BadgeView.cs, Expander.cs, SkeletonView.cs,
//   ShinyDataGrid.cs, ShinyVirtualizedGrid.cs, ShinyProgressBar.cs (shared cell helper: TemplateHostCells.cs).

[Scaffold(typeof(Shiny.Maui.Controls.ShinyButton))]
partial class ShinyButton { }

// Note: AutoCompleteEntry exposes EventHandler<object?> which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3;
// add a custom wrapper in its own file once autocomplete screens are implemented.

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
