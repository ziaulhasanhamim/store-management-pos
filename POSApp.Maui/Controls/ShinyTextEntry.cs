using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using ShinyTextEntryControl = Shiny.Maui.Controls.TextEntry;

namespace POSApp.Maui.Controls;

public sealed class ShinyTextEntryState
{
    public ShinyTextEntryControl? Control { get; set; }
    public Microsoft.Maui.Controls.Entry? InnerEntry { get; set; }
    public Action? OnFocused { get; set; }
    public Action? OnUnfocused { get; set; }
    public Action? OnCompleted { get; set; }
    public Action<Microsoft.Maui.Controls.Entry?>? OnEntryAttached { get; set; }
    public int LastFocusToken { get; set; }

    public void HandleFocused(object? sender, FocusEventArgs e) => OnFocused?.Invoke();
    public void HandleUnfocused(object? sender, FocusEventArgs e) => OnUnfocused?.Invoke();
    public void HandleCompleted(object? sender, EventArgs e) => OnCompleted?.Invoke();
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
    [Prop] private Action? _onFocused;
    [Prop] private Action? _onUnfocused;
    [Prop] private Action? _onCompleted;
    [Prop] private Action<Microsoft.Maui.Controls.Entry?>? _onEntryAttached;
    [Prop] private Keyboard? _keyboard;
    [Prop] private ReturnType? _returnType;
    [Prop] private bool _isEnabled = true;
    [Prop] private bool _isReadOnly;
    [Prop] private bool _isPassword;
    [Prop] private int _focusToken;
    [Prop] private double? _heightRequest;
    [Prop] private double? _widthRequest;
    [Prop] private Thickness? _margin;
    [Prop] private TextAlignment? _horizontalTextAlignment;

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
            .IsPassword(_isPassword)
            .IsEnabled(_isEnabled);

        if (_placeholder is not null) entry.Placeholder(_placeholder);
        if (_text is not null) entry.Text(_text);
        if (_onTextChanged is not null) entry.OnTextChanged(_onTextChanged);
        if (_heightRequest is { } h) entry.HeightRequest(h is > 0 and < 40 ? 40 : h);
        if (_widthRequest is { } w) entry.WidthRequest(w);
        if (_margin is { } m) entry.Margin(m);
        if (_verticalOptions is { } vo) entry.VerticalOptions(vo);

        return entry;
    }

    public void FocusInput()
    {
        try
        {
            State.InnerEntry?.Focus();
        }
        catch
        {
            // Focus is best-effort on Skia platforms.
        }
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        State.OnFocused = _onFocused;
        State.OnUnfocused = _onUnfocused;
        State.OnCompleted = _onCompleted;
        State.OnEntryAttached = _onEntryAttached;
        if (State.Control is { } control)
        {
            NormalizeSkiaLayout(control);
            SyncFocusSubscription(control);
            if (_focusToken > 0 && _focusToken != State.LastFocusToken)
            {
                State.LastFocusToken = _focusToken;
                FocusInput();
            }
        }
    }

    protected override void OnWillUnmount()
    {
        DetachFocusSubscription();
        State.OnFocused = null;
        State.OnUnfocused = null;
        State.OnCompleted = null;
        State.OnEntryAttached?.Invoke(null);
        State.OnEntryAttached = null;
        State.Control = null;
        base.OnWillUnmount();
    }

    private void AttachControl(ShinyTextEntryControl? control)
    {
        if (!ReferenceEquals(State.Control, control))
        {
            DetachFocusSubscription();
        }
        State.Control = control;
        State.OnFocused = _onFocused;
        State.OnUnfocused = _onUnfocused;
        State.OnCompleted = _onCompleted;
        State.OnEntryAttached = _onEntryAttached;
        if (control is not null)
        {
            NormalizeSkiaLayout(control);
            SyncFocusSubscription(control);
        }
    }

    private void SyncFocusSubscription(ShinyTextEntryControl control)
    {
        var inner = FindInnerEntry(control);
        if (inner is not null)
        {
            if (_horizontalTextAlignment is { } align && inner.HorizontalTextAlignment != align)
            {
                inner.HorizontalTextAlignment = align;
            }
            if (_keyboard is not null && !ReferenceEquals(inner.Keyboard, _keyboard))
            {
                inner.Keyboard = _keyboard;
            }
            if (_returnType is { } rt && inner.ReturnType != rt)
            {
                inner.ReturnType = rt;
            }
            if (inner.IsReadOnly != _isReadOnly)
            {
                inner.IsReadOnly = _isReadOnly;
            }
            if (inner.IsEnabled != _isEnabled)
            {
                inner.IsEnabled = _isEnabled;
            }
        }
        if (ReferenceEquals(State.InnerEntry, inner))
        {
            return;
        }
        DetachFocusSubscription();
        if (inner is not null)
        {
            inner.Focused += State.HandleFocused;
            inner.Unfocused += State.HandleUnfocused;
            inner.Completed += State.HandleCompleted;
            State.InnerEntry = inner;
            State.OnEntryAttached?.Invoke(inner);
        }
    }

    private void DetachFocusSubscription()
    {
        if (State.InnerEntry is { } prev)
        {
            prev.Focused -= State.HandleFocused;
            prev.Unfocused -= State.HandleUnfocused;
            prev.Completed -= State.HandleCompleted;
            State.InnerEntry = null;
            State.OnEntryAttached?.Invoke(null);
        }
    }

    private static Microsoft.Maui.Controls.Entry? FindInnerEntry(Microsoft.Maui.Controls.Element? root)
    {
        if (root is null) return null;
        if (root is Microsoft.Maui.Controls.Entry e) return e;
        if (root is Microsoft.Maui.Controls.ContentView cv && cv.Content is not null)
        {
            return FindInnerEntry(cv.Content);
        }
        if (root is Microsoft.Maui.Controls.Border b && b.Content is not null)
        {
            return FindInnerEntry(b.Content);
        }
        if (root is Microsoft.Maui.Controls.Layout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is Microsoft.Maui.Controls.Element el && FindInnerEntry(el) is { } found)
                {
                    return found;
                }
            }
        }
        return null;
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
