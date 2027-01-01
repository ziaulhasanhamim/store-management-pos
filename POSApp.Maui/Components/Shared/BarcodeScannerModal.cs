using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Analysis.Barcode;
using Shiny.Maui.Controls.Camera;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Direct MauiReactor wrapper over <see cref="Shiny.Maui.Controls.Camera.CameraView"/>
/// (avoids [Scaffold] codegen issues with complex event signatures).
/// </summary>
internal sealed class ShinyCameraHost : View<CameraView>
{
    public ShinyCameraHost(Action<CameraView?>? componentRefAction = null) : base(componentRefAction) { }

    public ShinyCameraHost IsActive(bool active)
    {
        this.Set(CameraView.IsActiveProperty, active);
        return this;
    }

    public ShinyCameraHost IsTorchOn(bool on)
    {
        this.Set(CameraView.IsTorchOnProperty, on);
        return this;
    }

    public ShinyCameraHost ShowDetectionOverlay(bool show)
    {
        this.Set(CameraView.ShowDetectionOverlayProperty, show);
        return this;
    }
}

/// <summary>
/// Modal camera barcode scanner with Torch toggle, Continuous/Single scan mode,
/// live decoded badge, graceful permission/camera fallback, and manual barcode entry.
/// </summary>
public sealed partial class BarcodeScannerModal : HookComponent
{
    [Inject] SoundFeedbackService _sound;
    [Inject] DeviceEssentials _essentials;

    private string _title = "Scan Barcode";
    private bool _continuousDefault;
    private Action<string>? _onScanned;
    private Action? _onClose;

    public BarcodeScannerModal Title(string title) { _title = title; return this; }
    public BarcodeScannerModal ContinuousDefault(bool value) { _continuousDefault = value; return this; }
    public BarcodeScannerModal OnScanned(Action<string> onScanned) { _onScanned = onScanned; return this; }
    public BarcodeScannerModal OnClose(Action onClose) { _onClose = onClose; return this; }

    public override VisualNode Render()
    {
        var (torchOn, setTorchOn) = UseState(false);
        var (continuous, setContinuous) = UseState(_continuousDefault);
        var (status, setStatus) = UseState("Initializing camera…");
        var (cameraUnavailable, setCameraUnavailable) = UseState(false);
        var (lastCode, setLastCode) = UseState<string?>(null);
        var (scanCount, setScanCount) = UseState(0);
        var (manualCode, setManualCode) = UseState(string.Empty);

        var cameraRef = UseRef<CameraView?>(null);
        var analyzerRef = UseRef<BarcodeAnalyzer?>(null);
        var continuousRef = UseRef(_continuousDefault);
        var lastTickRef = UseRef(0L);
        var lastValueRef = UseRef<string?>(null);
        var mountedRef = UseRef(true);
        var onScannedRef = UseRef(_onScanned);
        var onCloseRef = UseRef(_onClose);
        continuousRef.Current = continuous;
        onScannedRef.Current = _onScanned;
        onCloseRef.Current = _onClose;

        void EmitCode(string rawCode)
        {
            var code = rawCode.Trim();
            if (string.IsNullOrEmpty(code)) return;

            var now = Environment.TickCount64;
            if (string.Equals(lastValueRef.Current, code, StringComparison.OrdinalIgnoreCase)
                && now - lastTickRef.Current < 1100)
            {
                return;
            }
            lastValueRef.Current = code;
            lastTickRef.Current = now;

            _sound.PlaySuccess();
            _essentials.HapticClick();
            setLastCode(code);
            setScanCount(scanCount + 1);
            onScannedRef.Current?.Invoke(code);

            if (!continuousRef.Current)
            {
                onCloseRef.Current?.Invoke();
            }
        }

        async Task InitCameraAsync(CameraView cam)
        {
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var analyzer = new BarcodeAnalyzer();
                analyzer.BarcodesDetected += (_, args) =>
                {
                    var val = args.First?.Value;
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        UiHelpers.OnMainThread(() =>
                        {
                            if (mountedRef.Current) EmitCode(val);
                        });
                    }
                };
                analyzer.OnDetected = _ => Task.FromResult(continuousRef.Current);
                analyzerRef.Current = analyzer;
                cam.Analyzer = analyzer;

                cam.CameraError += (_, errArgs) =>
                {
                    UiHelpers.OnMainThread(() =>
                    {
                        if (!mountedRef.Current) return;
                        setCameraUnavailable(true);
                        setStatus($"Camera unavailable: {errArgs.Message}");
                    });
                };

                var granted = await cam.RequestPermissionAsync();
                if (!mountedRef.Current) return;
                if (!granted)
                {
                    setCameraUnavailable(true);
                    setStatus("Camera permission denied. Enable camera access in system settings or enter a barcode manually below.");
                    return;
                }

                var cameras = await cam.GetAvailableCamerasAsync();
                if (!mountedRef.Current) return;
                if (cameras.Count == 0)
                {
                    setCameraUnavailable(true);
                    setStatus("No camera detected on this device. Use a USB scanner or enter a barcode manually below.");
                    return;
                }

                await cam.StartAsync();
                cam.Scan();
                if (mountedRef.Current)
                {
                    setCameraUnavailable(false);
                    setStatus("Point camera at a barcode or QR code");
                }
            });
            if (res.IsFailure && !res.IsCanceled() && mountedRef.Current)
            {
                setCameraUnavailable(true);
                setStatus($"Camera unavailable ({res.UserMessage()}). Enter a barcode manually below.");
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                if (cameraRef.Current is { } cam)
                {
                    _ = ResultTaskExtensions.TryAsync(async () =>
                    {
                        cam.StopScanning();
                        await cam.StopAsync();
                    });
                }
            };
        }, []);

        void SubmitManual()
        {
            var code = manualCode.Trim();
            if (string.IsNullOrEmpty(code)) return;
            EmitCode(code);
            setManualCode(string.Empty);
        }

        return Grid("*", "*",
            BoxView()
                .Color(Color.FromArgb("#99000000"))
                .HFill()
                .VFill()
                .OnTapped(() => onCloseRef.Current?.Invoke()),

            Border(
                VStack(12,
                    // Header
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label(_title)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(17)
                                .FontAttributes(FontAttributes.Bold),
                            Label(status)
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        ).GridColumn(0),
                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .OnClicked(() => onCloseRef.Current?.Invoke())
                            .GridColumn(1)
                    ),

                    // Controls strip
                    HStack(8,
                        UiHelpers.Chip(continuous ? "Continuous ON" : "Single Scan", continuous, () =>
                        {
                            var next = !continuous;
                            setContinuous(next);
                            continuousRef.Current = next;
                            if (cameraRef.Current is { } cam)
                            {
                                _ = ResultTaskExtensions.TryAsync(() => { cam.Scan(); return Task.CompletedTask; });
                            }
                        }),
                        UiHelpers.Chip(torchOn ? "Torch ON" : "Torch OFF", torchOn, () => setTorchOn(!torchOn)),
                        lastCode is not null
                            ? new PillView()
                                .Text(scanCount > 1 ? $"Last: {lastCode} ({scanCount})" : $"Decoded: {lastCode}")
                                .Type(PillType.Success)
                                .FontSize(10)
                                .VCenter()
                            : null
                    ),

                    // Camera preview or graceful fallback
                    Border(
                        cameraUnavailable
                            ? VStack(8,
                                Label("Camera Scanner Unavailable")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(14)
                                    .FontAttributes(FontAttributes.Bold)
                                    .HCenter(),
                                Label(status)
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(12)
                                    .HorizontalTextAlignment(TextAlignment.Center)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                                    .HCenter()
                            )
                            .Padding(24)
                            .VCenter()
                            .HCenter()
                            : Grid("*", "*",
                                new ShinyCameraHost(cam =>
                                {
                                    if (cam is not null && !ReferenceEquals(cameraRef.Current, cam))
                                    {
                                        cameraRef.Current = cam;
                                        _ = InitCameraAsync(cam);
                                    }
                                })
                                .IsActive(!cameraUnavailable)
                                .IsTorchOn(torchOn)
                                .ShowDetectionOverlay(true)
                                .HFill()
                                .VFill()
                            )
                    )
                    .HeightRequest(290)
                    .BackgroundColor(Color.FromArgb("#0F172A"))
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                    // Manual barcode input fallback
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry()
                            .Placeholder("Type or USB-scan barcode (Enter to submit)…")
                            .Text(manualCode)
                            .OnTextChanged((_, e) => setManualCode(e.NewTextValue ?? string.Empty))
                            .OnCompleted(SubmitManual)
                            .HeightRequest(40)
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Submit")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(40)
                            .Margin(8, 0, 0, 0)
                            .OnClicked(SubmitManual)
                            .GridColumn(1)
                    )
                )
                .Padding(18)
            )
            .MaximumWidthRequest(540)
            .HFill()
            .VCenter()
            .Margin(16)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
        );
    }
}
