using Microsoft.Maui.Graphics;

namespace POSApp.Maui.Services;

/// <summary>
/// Single selectable item displayed inside the global <c>PickerOverlayHost</c>.
/// </summary>
public sealed record PickerOverlayItem(
    object Key,
    string Text,
    string? Subtitle,
    bool IsSelected);

/// <summary>
/// Immutable request payload describing the currently open floating picker overlay.
/// </summary>
public sealed record PickerOverlayRequest(
    Guid Id,
    string? Label,
    string Placeholder,
    string AllLabel,
    bool AllowClear,
    bool HasSelection,
    IReadOnlyList<PickerOverlayItem> Items,
    double MaxListHeight,
    Action<object?> OnPick,
    Action OnClose,
    Rect? AnchorBounds = null);

/// <summary>
/// Global singleton coordinator for rendering <c>SearchablePicker&lt;T&gt;</c> dropdowns as a
/// floating top-level overlay with zero inline layout shift.
/// </summary>
public sealed class PickerOverlayService
{
    public static Rect? GetPageBounds(Microsoft.Maui.Controls.VisualElement? element)
    {
        if (element is null || element.Width <= 0 || element.Height <= 0)
        {
            return null;
        }

        double x = 0;
        double y = 0;
        Microsoft.Maui.Controls.Element? cur = element;
        while (cur is not null && cur is not Microsoft.Maui.Controls.Page)
        {
            if (cur is Microsoft.Maui.Controls.VisualElement ve)
            {
                x += ve.X + ve.TranslationX;
                y += ve.Y + ve.TranslationY;
            }
            if (cur.Parent is Microsoft.Maui.Controls.ScrollView sv)
            {
                x -= sv.ScrollX;
                y -= sv.ScrollY;
            }
            cur = cur.Parent;
        }

        return new Rect(x, y, element.Width, element.Height);
    }
    public static PickerOverlayService Shared { get; set; } = new();

    public PickerOverlayRequest? Current { get; private set; }

    public event Action? Changed;

    public void Open(PickerOverlayRequest request)
    {
        Current = request;
        Changed?.Invoke();
    }

    public void Close(Guid? id = null)
    {
        if (Current is null) return;
        if (id.HasValue && Current.Id != id.Value) return;

        var closing = Current;
        Current = null;
        Changed?.Invoke();
        closing.OnClose?.Invoke();
    }
}
