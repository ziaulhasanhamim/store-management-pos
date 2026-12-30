using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using ShinyTextEntryControl = Shiny.Maui.Controls.TextEntry;

namespace POSApp.Maui.Controls;

/// <summary>
/// MauiReactor <see cref="Component"/> composing the bare scaffolded <see cref="TextEntry"/> wrapper.
/// Applies Skia layout normalization (removes double entryHost padding, enforces a 40px height floor,
/// and bounds row 0 to Star when fixed-height with no hint/counter).
/// </summary>
public sealed class ShinyTextEntry : Component
{
    private ShinyTextEntryControl? _control;
    private string? _placeholder;
    private string? _text;
    private Action<object?, TextChangedEventArgs>? _onTextChanged;
    private bool _isPassword;
    private double? _heightRequest;
    private double? _widthRequest;
    private Thickness? _margin;
    private LayoutOptions? _verticalOptions;

    public ShinyTextEntry Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public ShinyTextEntry Text(string text) { _text = text; return this; }
    public ShinyTextEntry OnTextChanged(Action<object?, TextChangedEventArgs> handler) { _onTextChanged = handler; return this; }
    public ShinyTextEntry IsPassword(bool isPassword) { _isPassword = isPassword; return this; }
    public ShinyTextEntry HeightRequest(double height) { _heightRequest = height; return this; }
    public ShinyTextEntry WidthRequest(double width) { _widthRequest = width; return this; }
    public ShinyTextEntry Margin(Thickness margin) { _margin = margin; return this; }
    public ShinyTextEntry Margin(double uniform) { _margin = new Thickness(uniform); return this; }
    public ShinyTextEntry Margin(double horizontal, double vertical) { _margin = new Thickness(horizontal, vertical); return this; }
    public ShinyTextEntry Margin(double left, double top, double right, double bottom) { _margin = new Thickness(left, top, right, bottom); return this; }
    public ShinyTextEntry VCenter() { _verticalOptions = LayoutOptions.Center; return this; }

    public override VisualNode Render()
    {
        var entry = new TextEntry(AttachControl)
            .IsPassword(_isPassword);

        if (_placeholder is not null) entry.Placeholder(_placeholder);
        if (_text is not null) entry.Text(_text);
        if (_onTextChanged is not null) entry.OnTextChanged(_onTextChanged);
        if (_heightRequest is { } h) entry.HeightRequest(h < 40 && h > 0 ? 40 : h);
        if (_widthRequest is { } w) entry.WidthRequest(w);
        if (_margin is { } m) entry.Margin(m);
        if (_verticalOptions is { } vo) entry.VerticalOptions(vo);

        return entry;
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        if (_control is not null)
        {
            NormalizeSkiaLayout(_control);
        }
    }

    protected override void OnWillUnmount()
    {
        _control = null;
        base.OnWillUnmount();
    }

    private void AttachControl(ShinyTextEntryControl? control)
    {
        _control = control;
        if (control is not null)
        {
            NormalizeSkiaLayout(control);
        }
    }

    private static void NormalizeSkiaLayout(ShinyTextEntryControl control)
    {
        if (control.Content is not Microsoft.Maui.Controls.Grid outerGrid
            || outerGrid.Children.Count == 0
            || outerGrid.Children[0] is not Microsoft.Maui.Controls.Border border)
        {
            return;
        }

        var isClassic = control.Variant == Shiny.Maui.Controls.TextEntryVariant.Classic;

        if (isClassic
            && border.Content is Microsoft.Maui.Controls.Grid innerGrid
            && innerGrid.Children.Count > 2
            && innerGrid.Children[2] is Microsoft.Maui.Controls.Grid entryHost
            && entryHost.Padding != Thickness.Zero)
        {
            entryHost.Padding = Thickness.Zero;
        }

        if (control.HeightRequest > 0 && control.HeightRequest < 40)
        {
            control.HeightRequest = 40;
        }

        if (outerGrid.RowDefinitions.Count > 0)
        {
            var shouldBoundRow = control.HeightRequest > 0
                && string.IsNullOrEmpty(control.HintText)
                && !control.ShowCharacterCount
                && isClassic;

            if (shouldBoundRow)
            {
                if (!outerGrid.RowDefinitions[0].Height.IsStar)
                {
                    outerGrid.RowDefinitions[0].Height = GridLength.Star;
                }

                if (border.MinimumHeightRequest != 0)
                {
                    border.MinimumHeightRequest = 0;
                }
            }
            else if (!outerGrid.RowDefinitions[0].Height.IsAuto)
            {
                outerGrid.RowDefinitions[0].Height = GridLength.Auto;
            }
        }
    }
}
