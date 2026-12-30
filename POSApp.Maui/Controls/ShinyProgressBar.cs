using MauiReactor;
using Microsoft.Maui.Graphics;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor <see cref="Component"/> composing the bare <see cref="ProgressBar"/> wrapper with app defaults.
/// </summary>
public sealed class ShinyProgressBar : Component
{
    private double _value;
    private double _minimum;
    private double _maximum = 100d;
    private double _trackHeight = 8d;
    private double _cornerRadius = 4d;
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

    public override VisualNode Render()
    {
        var bar = new ProgressBar()
            .Value(_value)
            .Minimum(_minimum)
            .Maximum(_maximum)
            .TrackHeight(_trackHeight)
            .CornerRadius(_cornerRadius)
            .UseGradient(_useGradient)
            .IsIndeterminate(_isIndeterminate)
            .PulseEnabled(_pulseEnabled);

        if (_barColor is not null) bar.BarColor(_barColor);
        if (_trackColor is not null) bar.TrackColor(_trackColor);
        if (_gradientStartColor is not null) bar.GradientStartColor(_gradientStartColor);
        if (_gradientEndColor is not null) bar.GradientEndColor(_gradientEndColor);

        return bar;
    }
}
