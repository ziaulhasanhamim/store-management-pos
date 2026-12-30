using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

internal static class ReportPageChrome
{
    public static readonly (string Key, string Label)[] Periods =
    [
        ("today", "Today"),
        ("week", "7 Days"),
        ("month", "This Month"),
        ("lastmonth", "Last Month"),
        ("year", "This Year")
    ];

    public static (DateOnly Start, DateOnly End) ResolveDateRange(string period)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var first = new DateOnly(today.Year, today.Month, 1);
        return period switch
        {
            "today" => (today, today),
            "week" => (today.AddDays(-6), today),
            "lastmonth" => (first.AddMonths(-1), first.AddDays(-1)),
            "year" => (new DateOnly(today.Year, 1, 1), today),
            _ => (first, today)
        };
    }

    public static string PeriodLabel(string period)
    {
        foreach (var (key, label) in Periods)
        {
            if (key == period) return label;
        }
        return "This Month";
    }

    public static Grid Header(
        string title,
        string subtitle,
        Action onBack,
        Func<Task> onRefresh,
        Func<Task>? onShare,
        bool loading,
        string refreshLabel = "Refresh") =>
        Component.Grid("Auto", "Auto,*,Auto",
            new ShinyButton()
                .Text("← Reports")
                .Type(ButtonType.Secondary)
                .Appearance(ButtonAppearance.Tonal)
                .HeightRequest(38)
                .Margin(0, 0, 12, 0)
                .OnClicked(onBack)
                .VCenter()
                .GridColumn(0),

            Component.VStack(2,
                Component.Label(title)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(20)
                    .FontAttributes(FontAttributes.Bold)
                    .LineBreakMode(Microsoft.Maui.LineBreakMode.TailTruncation),
                Component.Label(subtitle)
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(12)
                    .LineBreakMode(Microsoft.Maui.LineBreakMode.TailTruncation)
            )
            .VCenter()
            .GridColumn(1),

            Component.HStack(8,
                new ShinyButton()
                    .Text(refreshLabel)
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(38)
                    .IsBusy(loading)
                    .OnClicked(async () => await onRefresh()),
                onShare is not null
                    ? new ShinyButton()
                        .Text("Share")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(38)
                        .OnClicked(async () => await onShare())
                    : null
            )
            .VCenter()
            .Margin(12, 0, 0, 0)
            .GridColumn(2)
        );

    public static ScrollView PeriodBar(string period, Action<string> onChanged)
    {
        var idx = Math.Max(0, Array.FindIndex(Periods, p => p.Key == period));
        return Component.HScrollView(
            new ButtonGroup(
                Periods.Select(p =>
                    new ShinyButton()
                        .Text(p.Label)
                        .HeightRequest(36)
                        .FontSize(12)
                ).ToArray()
            )
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(idx)
            .SelectedAppearance(ButtonAppearance.Filled)
            .UnselectedAppearance(ButtonAppearance.Outlined)
            .CornerRadius(10)
            .OnSelectionChanged(e =>
            {
                if (e.SelectedIndex >= 0 && e.SelectedIndex < Periods.Length)
                {
                    var next = Periods[e.SelectedIndex].Key;
                    if (next != period) onChanged(next);
                }
            })
        );
    }

    public static Border ErrorBanner(string error, Action onRetry) =>
        Component.Border(
            Component.Grid("Auto", "*,Auto",
                Component.VStack(2,
                    Component.Label("Unable to load report")
                        .TextColor(BrandTheme.DangerSoftFg)
                        .FontSize(12)
                        .FontAttributes(FontAttributes.Bold),
                    Component.Label(error)
                        .TextColor(BrandTheme.DangerSoftFg)
                        .FontSize(12)
                        .LineBreakMode(Microsoft.Maui.LineBreakMode.WordWrap)
                )
                .VCenter()
                .GridColumn(0),
                new ShinyButton()
                    .Text("Retry")
                    .Type(ButtonType.Critical)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .Margin(12, 0, 0, 0)
                    .OnClicked(onRetry)
                    .VCenter()
                    .GridColumn(1)
            )
            .Padding(14, 10)
        )
        .BackgroundColor(BrandTheme.DangerSoft)
        .Stroke(BrandTheme.DangerSoftBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
}
