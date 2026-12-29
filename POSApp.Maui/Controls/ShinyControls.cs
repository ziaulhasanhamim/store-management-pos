using MauiReactor;

namespace POSApp.Maui.Controls;

[Scaffold(typeof(Shiny.Maui.Controls.ShinyButton))]
partial class ShinyButton { }

[Scaffold(typeof(Shiny.Maui.Controls.TextEntry))]
partial class TextEntry { }

// Note: AutoCompleteEntry exposes EventHandler<object?> which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3;
// add a custom wrapper once autocomplete screens are implemented.

[Scaffold(typeof(Shiny.Maui.Controls.PillView))]
partial class PillView { }

[Scaffold(typeof(Shiny.Maui.Controls.BadgeView))]
partial class BadgeView { }

[Scaffold(typeof(Shiny.Maui.Controls.Avatar))]
partial class Avatar { }

[Scaffold(typeof(Shiny.Maui.Controls.ChipGroup))]
partial class ChipGroup { }

[Scaffold(typeof(Shiny.Maui.Controls.ButtonGroup))]
partial class ButtonGroup { }

// Note: DataGrid exposes syntax unsupported by MauiReactor.ScaffoldGenerator 5.0.0-beta.3;
// wrap it manually when tabular report screens are implemented.

[Scaffold(typeof(Shiny.Maui.Controls.Expander))]
partial class Expander { }

[Scaffold(typeof(Shiny.Maui.Controls.Gauge))]
partial class Gauge { }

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
