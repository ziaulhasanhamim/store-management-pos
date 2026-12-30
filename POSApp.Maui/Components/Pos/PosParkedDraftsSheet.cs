using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Shared.DTOs;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

internal static class PosParkedDraftsSheet
{
    public static VisualNode Render(
        IReadOnlyList<SalesDraftRow> drafts,
        string currency,
        bool busy,
        Action onClose,
        Action<SalesDraftRow> onResume,
        Action<SalesDraftRow> onDiscard)
    {
        return Border(
            Grid("Auto,1,*", "*",
                // Header
                Grid("Auto", "*,Auto",
                    VStack(1,
                        Label($"Parked Carts ({drafts.Count})")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Tap Resume to hydrate a parked sale or Discard to remove it.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                    )
                    .VCenter()
                    .GridColumn(0),

                    new ShinyButton()
                        .Text("Close")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .OnClicked(onClose)
                        .GridColumn(1)
                )
                .Padding(16, 12)
                .GridRow(0),

                BoxView()
                    .HeightRequest(1)
                    .Color(BrandTheme.CardBorder)
                    .HFill()
                    .GridRow(1),

                // Bounded '*' virtualized list of parked carts
                new ShinyVirtualizedGrid<SalesDraftRow>()
                    .ItemsSource(drafts)
                    .ColumnCount(1)
                    .ItemSpacing(8)
                    .CellPadding(new Thickness(14, 12))
                    .EmptyText(busy ? "Loading parked carts…" : "No parked carts")
                    .RenderItem(row =>
                        Border(
                            Grid("Auto", "*,Auto",
                                VStack(2,
                                    Label(string.IsNullOrWhiteSpace(row.Number) ? "Draft" : $"#{row.Number}")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    Label(string.IsNullOrWhiteSpace(row.Customer) ? "Walk-in" : row.Customer)
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                )
                                .VCenter()
                                .GridColumn(0),
                                HStack(6,
                                    Label(UiHelpers.Money(row.Total, currency))
                                        .TextColor(BrandTheme.PrimaryText)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HorizontalTextAlignment(TextAlignment.End)
                                        .VCenter(),
                                    Button("Resume", () => onResume(row))
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HeightRequest(34)
                                        .CornerRadius(8)
                                        .Padding(12, 0)
                                        .BackgroundColor(BrandTheme.Primary)
                                        .TextColor(Colors.White)
                                        .IsEnabled(!busy)
                                        .VCenter(),
                                    Button("Discard", () => onDiscard(row))
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HeightRequest(34)
                                        .CornerRadius(8)
                                        .Padding(10, 0)
                                        .BackgroundColor(BrandTheme.DangerSoft)
                                        .TextColor(BrandTheme.DangerSoftFg)
                                        .BorderColor(BrandTheme.DangerSoftBorder)
                                        .BorderWidth(1)
                                        .IsEnabled(!busy)
                                        .VCenter()
                                )
                                .VCenter()
                                .GridColumn(1)
                            )
                            .ColumnSpacing(12)
                            .Padding(14, 10)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),
                        renderKey: $"{currency}:{busy}")
                    .GridRow(2)
            )
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius));
    }
}
