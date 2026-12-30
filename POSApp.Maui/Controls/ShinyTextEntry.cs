using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using ShinyTextEntryControl = Shiny.Maui.Controls.TextEntry;

namespace POSApp.Maui.Controls;

public sealed class ShinyTextEntryState
{
    public ShinyTextEntryControl? Control { get; set; }
}

/// <summary>
/// MauiReactor <see cref="Component{TState}"/> composing the bare scaffolded <see cref="TextEntry"/> wrapper.
/// Standard inputs use <see cref="PropAttribute"/>; Skia layout normalization lives here
/// (removes double entryHost padding, enforces a 40px height floor, and bounds row 0 to Star
/// when fixed-height with no hint/counter).
/// </summary>
public sealed partial class ShinyTextEntry : Component<ShinyTextEntryState>
{
    private LayoutOptions? _verticalOptions;

    [Prop] private string? _placeholder;
    [Prop] private string? _text;
    [Prop] private Action<object?, TextChangedEventArgs>? _onTextChanged;
    [Prop] private bool _isPassword;
    [Prop] private double? _heightRequest;
    [Prop] private double? _widthRequest;
    [Prop] private Thickness? _margin;

    public ShinyTextEntry Margin(double horizontal, double vertical)
    {
        _margin = new Thickness(horizontal, vertical);
        return this;
    }

    public ShinyTextEntry Margin(double left, double top, double right, double bottom)
    {
        _margin = new Thickness(left, top, right, bottom);
        return this;
    }

    public ShinyTextEntry VCenter()
    {
        _verticalOptions = LayoutOptions.Center;
        return this;
    }

    public override VisualNode Render()
    {
        var entry = new TextEntry(AttachControl)
            .IsPassword(_isPassword);

        if (_placeholder is not null) entry.Placeholder(_placeholder);
        if (_text is not null) entry.Text(_text);
        if (_onTextChanged is not null) entry.OnTextChanged(_onTextChanged);
        if (_heightRequest is { } h) entry.HeightRequest(h is > 0 and < 40 ? 40 : h);
        if (_widthRequest is { } w) entry.WidthRequest(w);
        if (_margin is { } m) entry.Margin(m);
        if (_verticalOptions is { } vo) entry.VerticalOptions(vo);

        return entry;
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        if (State.Control is { } control)
        {
            NormalizeSkiaLayout(control);
        }
    }

    protected override void OnWillUnmount()
    {
        State.Control = null;
        base.OnWillUnmount();
    }

    private void AttachControl(ShinyTextEntryControl? control)
    {
        State.Control = control;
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
