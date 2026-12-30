using MauiReactor;
using Microsoft.Maui.Graphics;
using NativeProgressBar = Shiny.Maui.Controls.ProgressBar;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor wrapper over <see cref="NativeProgressBar"/> using <c>this.Set(...)</c> BindableProperty
/// setters (ProgressBar exposes EventHandler&lt;double&gt; which trips MauiReactor.ScaffoldGenerator 5.0.0-beta.3).
/// </summary>
public sealed class ShinyProgressBar : ContentView<NativeProgressBar>
{
    public ShinyProgressBar()
    {
        this.Set(NativeProgressBar.MaximumProperty, 100d);
        this.Set(NativeProgressBar.TrackHeightProperty, 8d);
        this.Set(NativeProgressBar.CornerRadiusProperty, 4d);
    }

    public ShinyProgressBar Value(double value) { this.Set(NativeProgressBar.ValueProperty, value); return this; }
    public ShinyProgressBar Minimum(double value) { this.Set(NativeProgressBar.MinimumProperty, value); return this; }
    public ShinyProgressBar Maximum(double value) { this.Set(NativeProgressBar.MaximumProperty, value); return this; }
    public ShinyProgressBar TrackHeight(double value) { this.Set(NativeProgressBar.TrackHeightProperty, value); return this; }
    public ShinyProgressBar CornerRadius(double value) { this.Set(NativeProgressBar.CornerRadiusProperty, value); return this; }
    public ShinyProgressBar UseGradient(bool value) { this.Set(NativeProgressBar.UseGradientProperty, value); return this; }
    public ShinyProgressBar IsIndeterminate(bool value) { this.Set(NativeProgressBar.IsIndeterminateProperty, value); return this; }
    public ShinyProgressBar PulseEnabled(bool value) { this.Set(NativeProgressBar.PulseEnabledProperty, value); return this; }
    public ShinyProgressBar BarColor(Color color) { this.Set(NativeProgressBar.BarColorProperty, color); return this; }
    public ShinyProgressBar TrackColor(Color color) { this.Set(NativeProgressBar.TrackColorProperty, color); return this; }
    public ShinyProgressBar GradientStartColor(Color color) { this.Set(NativeProgressBar.GradientStartColorProperty, color); return this; }
    public ShinyProgressBar GradientEndColor(Color color) { this.Set(NativeProgressBar.GradientEndColorProperty, color); return this; }
}
