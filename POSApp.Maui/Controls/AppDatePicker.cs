using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Controls;

/// <summary>
/// Immutable payload for the currently open floating <see cref="AppDatePicker"/> overlay.
/// </summary>
public sealed record DatePickerOverlayRequest(
    Guid Id,
    string? Label,
    DateOnly? SelectedDate,
    int Hour,
    int Minute,
    bool IncludeTime,
    bool AllowClear,
    DateOnly? MinDate,
    DateOnly? MaxDate,
    Action<DateOnly?, int, int> OnCommit,
    Action OnClose);

/// <summary>
/// Global singleton coordinator so <see cref="AppDatePicker"/> always renders as a floating
/// overlay above page content with zero inline layout push.
/// </summary>
public sealed class DatePickerOverlayService
{
    public static DatePickerOverlayService Shared { get; set; } = new();

    public DatePickerOverlayRequest? Current { get; private set; }

    public event Action? Changed;

    public void Open(DatePickerOverlayRequest request)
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

/// <summary>
/// Top-level floating overlay host for <see cref="AppDatePicker"/>. Mount once in <c>AppShell</c>.
/// </summary>
public sealed partial class DatePickerOverlayHost : HookComponent
{
    private static readonly string[] Weekdays = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
    private static readonly int[] QuickMinutes = [0, 15, 30, 45];

    private int _tickVersion;

    public override VisualNode Render()
    {
        var overlay = DatePickerOverlayService.Shared;
        var (tick, setTick) = UseState(0);
        var lastReqIdRef = UseRef<Guid?>(null);
        var mountedRef = UseRef(true);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var (viewYear, setViewYear) = UseState(today.Year);
        var (viewMonth, setViewMonth) = UseState(today.Month);
        var (pickedDate, setPickedDate) = UseState<DateOnly?>(today);
        var (pickedHour, setPickedHour) = UseState(DateTime.Now.Hour);
        var (pickedMinute, setPickedMinute) = UseState((DateTime.Now.Minute / 5) * 5);

        UseEffect(() =>
        {
            mountedRef.Current = true;

            void OnChanged()
            {
                if (!mountedRef.Current) return;
                var next = Interlocked.Increment(ref _tickVersion);
                UiDispatch.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        setTick(next);
                    }
                });
            }

            overlay.Changed += OnChanged;
            return () =>
            {
                mountedRef.Current = false;
                overlay.Changed -= OnChanged;
            };
        }, []);

        _ = tick;
        var req = overlay.Current;
        if (req is null)
        {
            lastReqIdRef.Current = null;
            return BoxView()
                .WidthRequest(0)
                .HeightRequest(0)
                .InputTransparent(true);
        }

        if (lastReqIdRef.Current != req.Id)
        {
            lastReqIdRef.Current = req.Id;
            var seedDate = req.SelectedDate ?? ClampDate(today, req.MinDate, req.MaxDate);
            setViewYear(seedDate.Year);
            setViewMonth(seedDate.Month);
            setPickedDate(req.SelectedDate);
            setPickedHour(Math.Clamp(req.Hour, 0, 23));
            setPickedMinute(Math.Clamp(req.Minute, 0, 59));
        }

        var activeMonth = new DateOnly(viewYear, viewMonth, 1);
        var firstDayOffset = (int)activeMonth.DayOfWeek;
        var daysInMonth = DateTime.DaysInMonth(viewYear, viewMonth);

        bool IsAllowed(DateOnly d)
        {
            if (req.MinDate is { } min && d < min) return false;
            if (req.MaxDate is { } max && d > max) return false;
            return true;
        }

        void ShiftMonth(int delta)
        {
            var next = activeMonth.AddMonths(delta);
            setViewYear(next.Year);
            setViewMonth(next.Month);
        }

        void Close() => overlay.Close(req.Id);

        void Commit(DateOnly? date, int hour, int minute)
        {
            var onCommit = req.OnCommit;
            overlay.Close(req.Id);
            onCommit(date, Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59));
        }

        void ApplyPreset(DateOnly preset)
        {
            if (!IsAllowed(preset)) return;
            setPickedDate(preset);
            setViewYear(preset.Year);
            setViewMonth(preset.Month);
        }

        var cells = new List<VisualNode>(42);
        for (var i = 0; i < 42; i++)
        {
            var dayNum = i - firstDayOffset + 1;
            var row = i / 7;
            var col = i % 7;

            if (dayNum < 1 || dayNum > daysInMonth)
            {
                cells.Add(BoxView().HeightRequest(36).Color(Colors.Transparent).GridRow(row).GridColumn(col));
                continue;
            }

            var cellDate = new DateOnly(viewYear, viewMonth, dayNum);
            var enabled = IsAllowed(cellDate);
            var isSelected = pickedDate == cellDate;
            var isToday = cellDate == today;

            var bg = isSelected
                ? BrandTheme.Primary
                : isToday
                    ? BrandTheme.PrimarySoft
                    : Colors.Transparent;
            var stroke = isSelected
                ? BrandTheme.Primary
                : isToday
                    ? BrandTheme.PrimarySoftBorder
                    : Colors.Transparent;
            var fg = isSelected
                ? BrandTheme.OnPrimary
                : !enabled
                    ? BrandTheme.TextMuted.WithAlpha(0.45f)
                    : isToday
                        ? BrandTheme.PrimarySoftFg
                        : BrandTheme.TextPrimary;

            var dayLabel = dayNum.ToString(CultureInfo.InvariantCulture);
            var cell = Border(
                Label(dayLabel)
                    .TextColor(fg)
                    .FontSize(12)
                    .FontAttributes(isSelected || isToday ? FontAttributes.Bold : FontAttributes.None)
                    .HCenter()
                    .VCenter()
            )
            .HeightRequest(36)
            .BackgroundColor(bg)
            .Stroke(stroke)
            .StrokeThickness(isToday && !isSelected ? 1 : 0)
            .StrokeShape(RoundRectangle().CornerRadius(8))
            .Margin(1)
            .GridRow(row)
            .GridColumn(col);

            if (enabled)
            {
                cell = cell.OnTapped(() => setPickedDate(cellDate));
            }

            cells.Add(cell);
        }

        var yesterday = today.AddDays(-1);
        var monthTitle = activeMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        return Grid("*", "*",
            BoxView()
                .Color(Color.FromArgb("#66000000"))
                .HFill()
                .VFill()
                .OnTapped(Close),

            Border(
                VStack(10,
                    // Optional header title
                    !string.IsNullOrWhiteSpace(req.Label)
                        ? Label(req.Label!)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                        : null,

                    // Month header: <- January 2027 ->
                    Grid("Auto", "Auto,*,Auto",
                        Border(
                            Label("←")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .VCenter()
                        )
                        .WidthRequest(34)
                        .HeightRequest(34)
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(8))
                        .OnTapped(() => ShiftMonth(-1))
                        .GridColumn(0),

                        Label(monthTitle)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .HCenter()
                            .VCenter()
                            .GridColumn(1),

                        Border(
                            Label("→")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .VCenter()
                        )
                        .WidthRequest(34)
                        .HeightRequest(34)
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(8))
                        .OnTapped(() => ShiftMonth(1))
                        .GridColumn(2)
                    ),

                    // Quick preset chips
                    new ShinyFlexLayout([
                        PresetChip("Today", pickedDate == today, IsAllowed(today), () => ApplyPreset(today)),
                        PresetChip("Yesterday", pickedDate == yesterday, IsAllowed(yesterday), () => ApplyPreset(yesterday)),
                        req.AllowClear
                            ? PresetChip("Clear", !pickedDate.HasValue, true, () => setPickedDate(null))
                            : BoxView().WidthRequest(0).HeightRequest(0)
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    // Weekday row
                    Grid("Auto", "*,*,*,*,*,*,*",
                        Weekdays.Select((w, idx) =>
                            Label(w)
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .GridColumn(idx)).ToArray()
                    ),

                    // 7-col x 6-row calendar grid
                    Grid("38,38,38,38,38,38", "*,*,*,*,*,*,*", [.. cells]),

                    // Optional non-text time picker
                    req.IncludeTime
                        ? Border(
                            VStack(8,
                                Grid("Auto", "*,Auto,Auto,Auto",
                                    Label("Time (24h)")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(0),

                                    StepperPill("Hr", pickedHour.ToString("00", CultureInfo.InvariantCulture),
                                        () => setPickedHour((pickedHour + 23) % 24),
                                        () => setPickedHour((pickedHour + 1) % 24))
                                        .GridColumn(1),

                                    Label(":")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(15)
                                        .FontAttributes(FontAttributes.Bold)
                                        .Margin(4, 0)
                                        .VCenter()
                                        .GridColumn(2),

                                    StepperPill("Min", pickedMinute.ToString("00", CultureInfo.InvariantCulture),
                                        () => setPickedMinute((((pickedMinute / 5) * 5) + 55) % 60),
                                        () => setPickedMinute((((pickedMinute / 5) * 5) + 5) % 60))
                                        .GridColumn(3)
                                ),

                                HStack(6,
                                    QuickMinutes.Select(m =>
                                        PresetChip(
                                            $":{m:00}",
                                            pickedMinute == m,
                                            true,
                                            () => setPickedMinute(m))).ToArray()
                                )
                            )
                            .Padding(10)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,

                    BoxView()
                        .HeightRequest(1)
                        .Color(BrandTheme.CardBorder)
                        .HFill(),

                    // Footer: summary + Cancel / Done
                    Grid("Auto", "*,Auto,Auto",
                        Label(FormatSummary(pickedDate, pickedHour, pickedMinute, req.IncludeTime))
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .VCenter()
                            .GridColumn(0),

                        new ShinyButton()
                            .Text("Cancel")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .Padding(12, 0)
                            .Margin(8, 0, 6, 0)
                            .OnClicked(Close)
                            .GridColumn(1),

                        new ShinyButton()
                            .Text("Done")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(34)
                            .Padding(14, 0)
                            .OnClicked(() => Commit(pickedDate, pickedHour, pickedMinute))
                            .GridColumn(2)
                    )
                )
                .Padding(14)
            )
            .MaximumWidthRequest(352)
            .WidthRequest(344)
            .HCenter()
            .VCenter()
            .Margin(12)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
            .Shadow(Shadow()
                .Brush(Colors.Black)
                .Offset(0, 8)
                .Radius(22)
                .Opacity(BrandTheme.IsDark ? 0.50f : 0.18f))
        )
        .WithKey($"date-picker-overlay:{req.Id}");
    }

    private static DateOnly ClampDate(DateOnly value, DateOnly? min, DateOnly? max)
    {
        if (min is { } lo && value < lo) return lo;
        if (max is { } hi && value > hi) return hi;
        return value;
    }

    private static string FormatSummary(DateOnly? date, int hour, int minute, bool includeTime)
    {
        if (!date.HasValue) return "No date selected";
        return includeTime
            ? $"{date.Value:dd MMM yyyy} · {hour:00}:{minute:00}"
            : date.Value.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
    }

    private static VisualNode PresetChip(string text, bool active, bool enabled, Action onTap)
    {
        var border = Border(
            Label(text)
                .TextColor(active ? BrandTheme.OnPrimary : !enabled ? BrandTheme.TextMuted.WithAlpha(0.45f) : BrandTheme.TextSecondary)
                .FontSize(11)
                .FontAttributes(active ? FontAttributes.Bold : FontAttributes.None)
                .Padding(10, 5)
        )
        .BackgroundColor(active ? BrandTheme.Primary : BrandTheme.SurfaceSubtle)
        .Stroke(active ? BrandTheme.Primary : BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));

        return enabled ? border.OnTapped(onTap) : border;
    }

    private static VisualNode StepperPill(string _, string valueText, Action onDec, Action onInc) =>
        Border(
            HStack(2,
                Border(
                    Label("−")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold)
                        .HCenter()
                        .VCenter()
                )
                .WidthRequest(28)
                .HeightRequest(28)
                .BackgroundColor(Colors.Transparent)
                .StrokeThickness(0)
                .OnTapped(onDec),

                Label(valueText)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(13)
                    .FontAttributes(FontAttributes.Bold)
                    .WidthRequest(26)
                    .HorizontalTextAlignment(TextAlignment.Center)
                    .VCenter(),

                Border(
                    Label("+")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold)
                        .HCenter()
                        .VCenter()
                )
                .WidthRequest(28)
                .HeightRequest(28)
                .BackgroundColor(Colors.Transparent)
                .StrokeThickness(0)
                .OnTapped(onInc)
            )
            .Padding(2, 0)
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(8));
}

/// <summary>
/// Non-text, read-only date (and optional 24h time) picker rendered as a crisp clickable field
/// opening a floating calendar + stepper overlay (<see cref="DatePickerOverlayHost"/>).
/// Supports both <see cref="DateOnly"/>/<see cref="DateOnly?"/> and <see cref="DateTime"/>/<see cref="DateTime?"/>.
/// </summary>
public sealed class AppDatePicker : HookComponent
{
    private DateOnly? _dateValue;
    private DateTime? _dateTimeValue;
    private bool _useDateTime;
    private bool _includeTime;
    private string? _label;
    private string _placeholder = "Select date…";
    private bool _allowClear;
    private DateOnly? _minDate;
    private DateOnly? _maxDate;
    private bool _compact;
    private double? _widthRequest;
    private Action<DateOnly?>? _onChanged;
    private Action<DateOnly>? _onDateChanged;
    private Action<DateTime?>? _onDateTimeChanged;
    private Action<DateTime>? _onDateTimeSelected;

    public AppDatePicker Value(DateOnly? value)
    {
        _dateValue = value;
        _useDateTime = false;
        return this;
    }

    public AppDatePicker DateTimeValue(DateTime? value)
    {
        _dateTimeValue = value;
        _dateValue = value.HasValue ? DateOnly.FromDateTime(value.Value) : null;
        _useDateTime = true;
        return this;
    }

    public AppDatePicker IncludeTime(bool include = true)
    {
        _includeTime = include;
        return this;
    }

    public AppDatePicker Label(string? label)
    {
        _label = label;
        return this;
    }

    public AppDatePicker Placeholder(string placeholder)
    {
        _placeholder = placeholder;
        return this;
    }

    public AppDatePicker AllowClear(bool allow = true)
    {
        _allowClear = allow;
        return this;
    }

    public AppDatePicker MinDate(DateOnly? min)
    {
        _minDate = min;
        return this;
    }

    public AppDatePicker MaxDate(DateOnly? max)
    {
        _maxDate = max;
        return this;
    }

    public AppDatePicker Compact(bool compact = true)
    {
        _compact = compact;
        return this;
    }

    public AppDatePicker WidthRequest(double width)
    {
        _widthRequest = width;
        return this;
    }

    public AppDatePicker OnChanged(Action<DateOnly?> callback)
    {
        _onChanged = callback;
        return this;
    }

    public AppDatePicker OnDateChanged(Action<DateOnly> callback)
    {
        _onDateChanged = callback;
        return this;
    }

    public AppDatePicker OnDateTimeChanged(Action<DateTime?> callback)
    {
        _onDateTimeChanged = callback;
        _useDateTime = true;
        return this;
    }

    public AppDatePicker OnDateTimeSelected(Action<DateTime> callback)
    {
        _onDateTimeSelected = callback;
        _useDateTime = true;
        return this;
    }

    public override VisualNode Render()
    {
        var overlay = DatePickerOverlayService.Shared;
        var idRef = UseRef(Guid.Empty);
        if (idRef.Current == Guid.Empty)
        {
            idRef.Current = Guid.NewGuid();
        }
        var myId = idRef.Current;
        var mountedRef = UseRef(true);
        var (isOpen, setIsOpen) = UseState(overlay.Current?.Id == myId);
        var isOpenRef = UseRef(isOpen);
        isOpenRef.Current = isOpen;

        UseEffect(() =>
        {
            mountedRef.Current = true;

            void OnChanged()
            {
                if (!mountedRef.Current) return;
                var next = overlay.Current?.Id == myId;
                if (next != isOpenRef.Current)
                {
                    isOpenRef.Current = next;
                    UiDispatch.OnMainThread(() =>
                    {
                        if (mountedRef.Current)
                        {
                            setIsOpen(next);
                        }
                    });
                }
            }

            overlay.Changed += OnChanged;
            return () =>
            {
                mountedRef.Current = false;
                overlay.Changed -= OnChanged;
                overlay.Close(myId);
            };
        }, []);

        var currentDate = _useDateTime
            ? (_dateTimeValue.HasValue ? DateOnly.FromDateTime(_dateTimeValue.Value) : (DateOnly?)null)
            : _dateValue;
        var currentHour = _useDateTime && _dateTimeValue.HasValue ? _dateTimeValue.Value.Hour : DateTime.Now.Hour;
        var currentMinute = _useDateTime && _dateTimeValue.HasValue ? _dateTimeValue.Value.Minute : (DateTime.Now.Minute / 5) * 5;
        var hasValue = currentDate.HasValue;

        var displayText = hasValue
            ? (_includeTime
                ? $"{currentDate!.Value:dd MMM yyyy} · {currentHour:00}:{currentMinute:00}"
                : currentDate!.Value.ToString("dd MMM yyyy", CultureInfo.InvariantCulture))
            : _placeholder;

        void EmitValue(DateOnly? date, int hour, int minute)
        {
            _onChanged?.Invoke(date);
            if (date.HasValue)
            {
                _onDateChanged?.Invoke(date.Value);
                var dt = date.Value.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Local);
                _onDateTimeChanged?.Invoke(dt);
                _onDateTimeSelected?.Invoke(dt);
            }
            else
            {
                _onDateTimeChanged?.Invoke(null);
            }
        }

        void OpenOverlay()
        {
            if (overlay.Current?.Id == myId)
            {
                overlay.Close(myId);
                return;
            }

            var label = _label;
            var includeTime = _includeTime;
            var allowClear = _allowClear;
            var minDate = _minDate;
            var maxDate = _maxDate;

            overlay.Open(new DatePickerOverlayRequest(
                Id: myId,
                Label: label,
                SelectedDate: currentDate,
                Hour: currentHour,
                Minute: currentMinute,
                IncludeTime: includeTime,
                AllowClear: allowClear,
                MinDate: minDate,
                MaxDate: maxDate,
                OnCommit: EmitValue,
                OnClose: () =>
                {
                    if (mountedRef.Current && isOpenRef.Current)
                    {
                        isOpenRef.Current = false;
                        UiDispatch.OnMainThread(() =>
                        {
                            if (mountedRef.Current)
                            {
                                setIsOpen(false);
                            }
                        });
                    }
                }));
        }

        var highlighted = overlay.Current?.Id == myId || isOpen;

        var trigger = Border(
            Grid("*", "*,Auto",
                Border(
                    Grid("*", "*,Auto",
                        MauiReactor.Component.Label(displayText)
                            .TextColor(hasValue ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                            .FontSize(_compact ? 12 : 13)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .MaxLines(1)
                            .VCenter()
                            .GridColumn(0),

                        HStack(4,
                            MauiReactor.Component.Label("Cal")
                                .TextColor(highlighted ? BrandTheme.PrimarySoftFg : BrandTheme.TextMuted)
                                .FontSize(10)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            MauiReactor.Component.Label(highlighted ? "▴" : "▾")
                                .TextColor(highlighted ? BrandTheme.Primary : BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                        )
                        .Margin(8, 0, 0, 0)
                        .VCenter()
                        .GridColumn(1)
                    )
                    .Padding(12, 0, (hasValue && _allowClear) ? 6 : 12, 0)
                )
                .BackgroundColor(Colors.Transparent)
                .StrokeThickness(0)
                .OnTapped(OpenOverlay)
                .GridColumn(0),

                (hasValue && _allowClear)
                    ? Border(
                        MauiReactor.Component.Label("×")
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
                    .OnTapped(() =>
                    {
                        overlay.Close(myId);
                        EmitValue(null, 0, 0);
                    })
                    .GridColumn(1)
                    : null
            )
        )
        .BackgroundColor(highlighted ? BrandTheme.CardElevated : BrandTheme.CardSurface)
        .Stroke(highlighted ? BrandTheme.Primary : BrandTheme.CardBorder)
        .StrokeThickness(highlighted ? 1.5 : 1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
        .HeightRequest(_compact ? 38 : 42);

        if (_widthRequest is { } width)
        {
            trigger = trigger.WidthRequest(width);
        }

        if (string.IsNullOrWhiteSpace(_label))
        {
            return trigger;
        }

        var container = VStack(4,
            MauiReactor.Component.Label(_label!)
                .TextColor(BrandTheme.TextSecondary)
                .FontSize(11)
                .FontAttributes(FontAttributes.Bold)
                .LineBreakMode(LineBreakMode.TailTruncation),
            trigger
        );
        return _widthRequest is { } cw ? container.WidthRequest(cw) : container;
    }
}
