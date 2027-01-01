using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public enum LayoutTier
{
    Phone,
    Tablet,
    Desktop
}

internal static class UiHelpers
{
    public static LayoutTier GetTier(double width) =>
        width < 640 ? LayoutTier.Phone : width < 1024 ? LayoutTier.Tablet : LayoutTier.Desktop;

    public static void OnMainThread(Action action)
    {
        try
        {
            if (MainThread.IsMainThread)
            {
                action();
            }
            else
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[ui-dispatch] {ex}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-dispatch] {ex}");
        }
    }

    public static string CurrencySymbol(string? currency) =>
        string.Equals(currency?.Trim(), "BDT", StringComparison.OrdinalIgnoreCase)
            ? "৳"
            : (string.IsNullOrWhiteSpace(currency) ? "৳" : currency.Trim());

    public static string Money(decimal value, string currency = "BDT") =>
        string.Equals(currency?.Trim(), "BDT", StringComparison.OrdinalIgnoreCase)
            ? $"৳{value:N2}"
            : $"{value:N2} {currency}";

    public static string ShortMoney(decimal value, string currency = "BDT")
    {
        var isBdt = string.Equals(currency?.Trim(), "BDT", StringComparison.OrdinalIgnoreCase);
        var abs = Math.Abs(value);
        if (abs >= 1_000_000m) return isBdt ? $"৳{value / 1_000_000m:0.##}M" : $"{value / 1_000_000m:0.##}M {currency}";
        if (abs >= 1_000m) return isBdt ? $"৳{value / 1_000m:0.#}K" : $"{value / 1_000m:0.#}K {currency}";
        return isBdt ? $"৳{value:N0}" : $"{value:N0} {currency}";
    }

    public static string GreetingForNow()
    {
        var hour = DateTime.Now.Hour;
        if (hour < 12) return "Good morning";
        if (hour < 17) return "Good afternoon";
        return "Good evening";
    }

    public static Border Card(VisualNode child, double padding = 18, double radius = BrandTheme.CardRadius, Color? background = null, Color? border = null) =>
        Border(
            ContentView(child)
                .Padding(padding)
        )
        .BackgroundColor(background ?? BrandTheme.CardSurface)
        .Stroke(border ?? BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(radius));

    public static VisualNode KpiTile(string title, string value, string hint, Color accent, bool compact = false) =>
        Border(
            VStack(compact ? 4 : 6,
                HStack(6,
                    BoxView()
                        .WidthRequest(8)
                        .HeightRequest(8)
                        .CornerRadius(4)
                        .Color(accent)
                        .VCenter(),
                    Label(title)
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(compact ? 11 : 12)
                        .FontAttributes(FontAttributes.Bold)
                        .LineBreakMode(LineBreakMode.TailTruncation)
                ),
                Label(value)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(compact ? 17 : 20)
                    .FontAttributes(FontAttributes.Bold)
                    .LineBreakMode(LineBreakMode.TailTruncation),
                Label(hint)
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(11)
                    .LineBreakMode(LineBreakMode.TailTruncation)
            )
            .Padding(compact ? 12 : 16)
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));

    public static Border ErrorBanner(string message) =>
        Border(
            HStack(10,
                BoxView()
                    .WidthRequest(4)
                    .CornerRadius(2)
                    .Color(BrandTheme.DangerSoftFg)
                    .VFill(),
                Label(message)
                    .TextColor(BrandTheme.DangerSoftFg)
                    .FontSize(13)
                    .LineBreakMode(LineBreakMode.WordWrap)
                    .VCenter()
            )
            .Padding(12, 10)
        )
        .BackgroundColor(BrandTheme.DangerSoft)
        .Stroke(BrandTheme.DangerSoftBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

    public static Border SuccessBanner(string message) =>
        Border(
            HStack(10,
                BoxView()
                    .WidthRequest(4)
                    .CornerRadius(2)
                    .Color(BrandTheme.SuccessSoftFg)
                    .VFill(),
                Label(message)
                    .TextColor(BrandTheme.SuccessSoftFg)
                    .FontSize(13)
                    .LineBreakMode(LineBreakMode.WordWrap)
                    .VCenter()
            )
            .Padding(12, 10)
        )
        .BackgroundColor(BrandTheme.SuccessSoft)
        .Stroke(BrandTheme.SuccessSoftBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

    public static Border EmptyState(string title, string subtitle) =>
        Border(
            VStack(6,
                Label(title)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold)
                    .HCenter(),
                Label(subtitle)
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(12)
                    .HorizontalTextAlignment(TextAlignment.Center)
                    .HCenter()
            )
            .Padding(24)
        )
        .BackgroundColor(BrandTheme.CardElevated)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));

    public static Border Chip(string label, bool selected, Action onTap) =>
        Border(
            Label(label)
                .TextColor(selected ? Colors.White : BrandTheme.TextSecondary)
                .FontSize(12)
                .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                .Padding(12, 6)
        )
        .BackgroundColor(selected ? BrandTheme.Primary : BrandTheme.SurfaceSubtle)
        .Stroke(selected ? BrandTheme.Primary : BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
        .OnTapped(onTap);

    public static VisualNode InfoRow(string label, string value, Color? valueColor = null) =>
        Grid("Auto", "140,*",
            Label(label)
                .TextColor(BrandTheme.TextSecondary)
                .FontSize(13)
                .VCenter()
                .GridColumn(0),
            Label(value)
                .TextColor(valueColor ?? BrandTheme.TextPrimary)
                .FontSize(13)
                .FontAttributes(FontAttributes.Bold)
                .LineBreakMode(LineBreakMode.WordWrap)
                .VCenter()
                .GridColumn(1)
        );

    public static Border SegmentedTabs(IReadOnlyList<(string Key, string Label)> tabs, string activeKey, Action<string> onSelect) =>
        Border(
            HStack(4,
                tabs.Select(tab =>
                {
                    var selected = tab.Key == activeKey;
                    return Border(
                        Label(tab.Label)
                            .TextColor(selected ? Colors.White : BrandTheme.TextSecondary)
                            .FontSize(12)
                            .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                            .Padding(12, 7)
                            .HCenter()
                    )
                    .BackgroundColor(selected ? BrandTheme.Primary : Colors.Transparent)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                    .OnTapped(() => onSelect(tab.Key));
                })
            )
            .Padding(4)
        )
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

    public static PillType PillForStock(decimal stock, int reorderLevel, bool isNonStocked)
    {
        if (isNonStocked) return PillType.Info;
        if (stock <= 0) return PillType.Critical;
        if (reorderLevel > 0 && stock <= reorderLevel) return PillType.Warning;
        if (stock <= 5) return PillType.Warning;
        return PillType.Success;
    }

    public static string StockLabel(decimal stock, string unit, bool isNonStocked) =>
        isNonStocked ? "Non-stocked" : $"{stock:0.##} {unit}";
}
