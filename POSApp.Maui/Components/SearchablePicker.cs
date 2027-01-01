using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

/// <summary>
/// Reusable searchable dropdown picker with selected label, optional clear button,
/// and global floating overlay powered by <see cref="PickerOverlayService"/> (zero inline layout push).
/// </summary>
public sealed class SearchablePicker<T> : HookComponent
{
    private IReadOnlyList<T> _items = [];
    private Func<T, int>? _idSelector;
    private Func<T, string>? _labelSelector;
    private Func<T, string?>? _subtitleSelector;
    private int? _selectedId;
    private string? _title;
    private string _placeholder = "Select…";
    private string _searchPlaceholder = "Search…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private double _maxListHeight = 280;
    private Action<int?>? _onSelectedId;
    private Action<T?>? _onSelectedItem;

    public SearchablePicker<T> Items(IReadOnlyList<T> items)
    {
        _items = items;
        return this;
    }

    public SearchablePicker<T> IdSelector(Func<T, int> selector)
    {
        _idSelector = selector;
        return this;
    }

    public SearchablePicker<T> LabelSelector(Func<T, string> selector)
    {
        _labelSelector = selector;
        return this;
    }

    public SearchablePicker<T> SubtitleSelector(Func<T, string?> selector)
    {
        _subtitleSelector = selector;
        return this;
    }

    public SearchablePicker<T> SelectedId(int? id)
    {
        _selectedId = id;
        return this;
    }

    public SearchablePicker<T> Title(string? title)
    {
        _title = title;
        return this;
    }

    public SearchablePicker<T> Placeholder(string placeholder)
    {
        _placeholder = placeholder;
        return this;
    }

    public SearchablePicker<T> SearchPlaceholder(string placeholder)
    {
        _searchPlaceholder = placeholder;
        return this;
    }

    public SearchablePicker<T> AllLabel(string? label)
    {
        _allLabel = label;
        return this;
    }

    public SearchablePicker<T> AllowClear(bool allow = true)
    {
        _allowClear = allow;
        return this;
    }

    public SearchablePicker<T> Compact(bool compact = true)
    {
        _compact = compact;
        return this;
    }

    public SearchablePicker<T> MaxListHeight(double height)
    {
        _maxListHeight = height;
        return this;
    }

    public SearchablePicker<T> OnSelectedId(Action<int?> callback)
    {
        _onSelectedId = callback;
        return this;
    }

    public SearchablePicker<T> OnSelectedItem(Action<T?> callback)
    {
        _onSelectedItem = callback;
        return this;
    }

    public override VisualNode Render()
    {
        var overlay = PickerOverlayService.Shared;
        var idRef = UseRef(Guid.Empty);
        if (idRef.Current == Guid.Empty)
        {
            idRef.Current = Guid.NewGuid();
        }
        var myId = idRef.Current;

        var mountedRef = UseRef(true);
        var triggerRef = UseRef<Microsoft.Maui.Controls.Border?>(null);
        var (isOpen, setIsOpen) = UseState(overlay.Current?.Id == myId);
        var isOpenRef = UseRef(isOpen);
        isOpenRef.Current = isOpen;

        UseEffect(() =>
        {
            mountedRef.Current = true;

            void OnOverlayChanged()
            {
                if (!mountedRef.Current) return;
                var nextOpen = overlay.Current?.Id == myId;
                if (nextOpen != isOpenRef.Current)
                {
                    isOpenRef.Current = nextOpen;
                    UiHelpers.OnMainThread(() =>
                    {
                        if (mountedRef.Current)
                        {
                            setIsOpen(nextOpen);
                        }
                    });
                }
            }

            overlay.Changed += OnOverlayChanged;
            return () =>
            {
                mountedRef.Current = false;
                overlay.Changed -= OnOverlayChanged;
                overlay.Close(myId);
            };
        }, []);

        var idFn = _idSelector ?? (_ => 0);
        var labelFn = _labelSelector ?? (item => item?.ToString() ?? string.Empty);
        var subFn = _subtitleSelector;

        T? selectedItem = default;
        var hasSelected = false;
        if (_selectedId.HasValue)
        {
            foreach (var item in _items)
            {
                if (idFn(item) == _selectedId.Value)
                {
                    selectedItem = item;
                    hasSelected = true;
                    break;
                }
            }
        }

        var displayLabel = hasSelected
            ? labelFn(selectedItem!)
            : _allLabel ?? _placeholder;

        void Select(int? id, T? item)
        {
            overlay.Close(myId);
            _onSelectedId?.Invoke(id);
            _onSelectedItem?.Invoke(item);
        }

        void ToggleOverlay()
        {
            if (overlay.Current?.Id == myId)
            {
                overlay.Close(myId);
                return;
            }

            var snapshotItems = _items;
            var overlayItems = new List<PickerOverlayItem>(snapshotItems.Count);
            foreach (var item in snapshotItems)
            {
                var itemId = idFn(item);
                overlayItems.Add(new PickerOverlayItem(
                    Key: itemId,
                    Text: labelFn(item),
                    Subtitle: subFn?.Invoke(item),
                    IsSelected: _selectedId == itemId));
            }

            var headerLabel = !string.IsNullOrWhiteSpace(_title)
                ? _title
                : _placeholder;

            var clearLabel = !string.IsNullOrWhiteSpace(_allLabel)
                ? _allLabel!
                : _placeholder;

            var onSelectedId = _onSelectedId;
            var onSelectedItem = _onSelectedItem;

            overlay.Open(new PickerOverlayRequest(
                Id: myId,
                Label: headerLabel,
                Placeholder: _searchPlaceholder,
                AllLabel: clearLabel,
                AllowClear: _allowClear || !string.IsNullOrEmpty(_allLabel),
                HasSelection: hasSelected,
                Items: overlayItems,
                MaxListHeight: _maxListHeight,
                OnPick: key =>
                {
                    if (key is null)
                    {
                        onSelectedId?.Invoke(null);
                        onSelectedItem?.Invoke(default);
                        return;
                    }

                    if (key is int pickedId)
                    {
                        T? found = default;
                        foreach (var item in snapshotItems)
                        {
                            if (idFn(item) == pickedId)
                            {
                                found = item;
                                break;
                            }
                        }
                        onSelectedId?.Invoke(pickedId);
                        onSelectedItem?.Invoke(found);
                    }
                },
                OnClose: () =>
                {
                    if (mountedRef.Current && isOpenRef.Current)
                    {
                        isOpenRef.Current = false;
                        UiHelpers.OnMainThread(() =>
                        {
                            if (mountedRef.Current)
                            {
                                setIsOpen(false);
                            }
                        });
                    }
                },
                AnchorBounds: PickerOverlayService.GetPageBounds(triggerRef.Current)));
        }

        var highlighted = overlay.Current?.Id == myId || isOpen;

        return Border(b => triggerRef.Current = b,
            Grid("*", "*,Auto",
                // Separate inner tap region so tapping clear '×' never bubbles into toggle
                Border(
                    Grid("*", "*,Auto",
                        Label(displayLabel)
                            .TextColor(hasSelected ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.None)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .MaxLines(1)
                            .VCenter()
                            .GridColumn(0),

                        Label(highlighted ? "▴" : "▾")
                            .TextColor(highlighted ? BrandTheme.Primary : BrandTheme.TextMuted)
                            .FontSize(12)
                            .Margin(6, 0, 0, 0)
                            .VCenter()
                            .GridColumn(1)
                    )
                    .Padding(12, 0, (hasSelected && _allowClear) ? 6 : 12, 0)
                )
                .BackgroundColor(Colors.Transparent)
                .StrokeThickness(0)
                .OnTapped(ToggleOverlay)
                .GridColumn(0),

                (hasSelected && _allowClear)
                    ? Border(
                        Label("×")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold)
                            .HCenter()
                            .VCenter()
                    )
                    .WidthRequest(26)
                    .HeightRequest(26)
                    .StrokeThickness(0)
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeShape(RoundRectangle().CornerRadius(13))
                    .Margin(0, 0, 8, 0)
                    .VCenter()
                    .OnTapped(() => Select(null, default))
                    .GridColumn(1)
                    : null
            )
        )
        .BackgroundColor(highlighted ? BrandTheme.CardElevated : BrandTheme.CardSurface)
        .Stroke(highlighted ? BrandTheme.Primary : BrandTheme.CardBorder)
        .StrokeThickness(highlighted ? 1.5 : 1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
        .HeightRequest(_compact ? 38 : 42);
    }
}
