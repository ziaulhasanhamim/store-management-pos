using MauiReactor;
using Microsoft.Maui.Graphics;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor <see cref="Component"/> composing the bare <see cref="ProgressBar"/> wrapper with app defaults.
/// </summary>
public sealed partial class ShinyProgressBar : Component
{
    [Prop] private double _value;
    [Prop] private double _minimum;
    [Prop] private double _maximum = 100d;
    [Prop] private double _trackHeight = 8d;
    [Prop] private double _cornerRadius = 4d;
    [Prop] private bool _useGradient;
    [Prop] private bool _isIndeterminate;
    [Prop] private bool _pulseEnabled;
    [Prop] private Color? _barColor;
    [Prop] private Color? _trackColor;
    [Prop] private Color? _gradientStartColor;
    [Prop] private Color? _gradientEndColor;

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
