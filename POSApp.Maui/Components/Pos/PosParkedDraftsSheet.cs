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
using NativeBorder = Microsoft.Maui.Controls.Border;
using NativeButton = Microsoft.Maui.Controls.Button;
using NativeGrid = Microsoft.Maui.Controls.Grid;
using NativeLabel = Microsoft.Maui.Controls.Label;
using NativeRoundRectangle = Microsoft.Maui.Controls.Shapes.RoundRectangle;
using NativeVStack = Microsoft.Maui.Controls.VerticalStackLayout;
using NativeHStack = Microsoft.Maui.Controls.HorizontalStackLayout;
using NativeView = Microsoft.Maui.Controls.View;
using NativeColDef = Microsoft.Maui.Controls.ColumnDefinition;
using NativeLayoutOptions = Microsoft.Maui.Controls.LayoutOptions;

namespace POSApp.Maui.Components;

internal static class PosParkedDraftsSheet
{
    private sealed class DraftCellRefs
    {
        public required NativeBorder Root;
        public required NativeLabel NumberLabel;
        public required NativeLabel CustomerLabel;
        public required NativeLabel TotalLabel;
        public SalesDraftRow? BoundRow;
    }

    public static VisualNode Render(
        IReadOnlyList<SalesDraftRow> drafts,
        string currency,
        bool busy,
        Action onClose,
        Action<SalesDraftRow> onResume,
        Action<SalesDraftRow> onDiscard)
    {
        NativeView CreateDraftCell()
        {
            var numberLabel = new NativeLabel
            {
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };

            var customerLabel = new NativeLabel
            {
                FontSize = 11,
                LineBreakMode = LineBreakMode.TailTruncation
            };

            var totalLabel = new NativeLabel
            {
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End,
                VerticalOptions = NativeLayoutOptions.Center
            };

            var resumeBtn = new NativeButton
            {
                Text = "Resume",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 34,
                CornerRadius = 8,
                Padding = new Thickness(12, 0),
                VerticalOptions = NativeLayoutOptions.Center
            };

            var discardBtn = new NativeButton
            {
                Text = "Discard",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 34,
                CornerRadius = 8,
                Padding = new Thickness(10, 0),
                VerticalOptions = NativeLayoutOptions.Center
            };

            var leftCol = new NativeVStack
            {
                Spacing = 2,
                VerticalOptions = NativeLayoutOptions.Center,
                Children = { numberLabel, customerLabel }
            };

            var actionsRow = new NativeHStack
            {
                Spacing = 6,
                VerticalOptions = NativeLayoutOptions.Center,
                Children = { totalLabel, resumeBtn, discardBtn }
            };

            var grid = new NativeGrid
            {
                ColumnDefinitions =
                {
                    new NativeColDef(GridLength.Star),
                    new NativeColDef(GridLength.Auto)
                },
                ColumnSpacing = 12,
                Padding = new Thickness(14, 10)
            };
            NativeGrid.SetColumn(leftCol, 0);
            grid.Children.Add(leftCol);
            NativeGrid.SetColumn(actionsRow, 1);
            grid.Children.Add(actionsRow);

            var root = new NativeBorder
            {
                StrokeThickness = 1,
                StrokeShape = new NativeRoundRectangle { CornerRadius = new CornerRadius(BrandTheme.TileRadius) },
                Content = grid
            };

            var refs = new DraftCellRefs
            {
                Root = root,
                NumberLabel = numberLabel,
                CustomerLabel = customerLabel,
                TotalLabel = totalLabel
            };

            resumeBtn.Clicked += (_, _) =>
            {
                if (refs.BoundRow is { } row)
                {
                    onResume(row);
                }
            };

            discardBtn.Clicked += (_, _) =>
            {
                if (refs.BoundRow is { } row)
                {
                    onDiscard(row);
                }
            };

            resumeBtn.BackgroundColor = BrandTheme.Primary;
            resumeBtn.TextColor = Colors.White;
            discardBtn.BackgroundColor = BrandTheme.DangerSoft;
            discardBtn.TextColor = BrandTheme.DangerSoftFg;
            discardBtn.BorderColor = BrandTheme.DangerSoftBorder;
            discardBtn.BorderWidth = 1;

            root.Resources["refs"] = refs;
            return root;
        }

        void BindDraftCell(NativeView view, SalesDraftRow row)
        {
            if (view is not NativeBorder border
                || !border.Resources.TryGetValue("refs", out var obj)
                || obj is not DraftCellRefs r)
            {
                return;
            }

            r.BoundRow = row;
            r.Root.BackgroundColor = BrandTheme.CardElevated;
            r.Root.Stroke = BrandTheme.CardBorder;
            r.NumberLabel.Text = string.IsNullOrWhiteSpace(row.Number) ? "Draft" : $"#{row.Number}";
            r.NumberLabel.TextColor = BrandTheme.TextPrimary;
            r.CustomerLabel.Text = string.IsNullOrWhiteSpace(row.Customer) ? "Walk-in" : row.Customer;
            r.CustomerLabel.TextColor = BrandTheme.TextSecondary;
            r.TotalLabel.Text = UiHelpers.Money(row.Total, currency);
            r.TotalLabel.TextColor = BrandTheme.PrimaryText;
        }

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
                    .ItemCell(CreateDraftCell, BindDraftCell)
                    .GridRow(2)
            )
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius));
    }
}
