using MauiReactor;

namespace POSApp.Maui.Controls;

[Scaffold(typeof(Shiny.Maui.Controls.TextEntry))]
partial class TextEntry
{
    protected override void OnMount()
    {
        base.OnMount();
        NormalizeSkiaLayout();
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        NormalizeSkiaLayout();
    }

    private void NormalizeSkiaLayout()
    {
        if (NativeControl is null)
        {
            return;
        }

        if (NativeControl.Content is not Microsoft.Maui.Controls.Grid outerGrid
            || outerGrid.Children.Count == 0
            || outerGrid.Children[0] is not Microsoft.Maui.Controls.Border border)
        {
            return;
        }

        var isClassic = NativeControl.Variant == Shiny.Maui.Controls.TextEntryVariant.Classic;

        if (isClassic
            && border.Content is Microsoft.Maui.Controls.Grid innerGrid
            && innerGrid.Children.Count > 2
            && innerGrid.Children[2] is Microsoft.Maui.Controls.Grid entryHost
            && entryHost.Padding != Microsoft.Maui.Thickness.Zero)
        {
            entryHost.Padding = Microsoft.Maui.Thickness.Zero;
        }

        if (NativeControl.HeightRequest > 0 && NativeControl.HeightRequest < 40)
        {
            NativeControl.HeightRequest = 40;
        }

        if (outerGrid.RowDefinitions.Count > 0)
        {
            var shouldBoundRow = NativeControl.HeightRequest > 0
                && string.IsNullOrEmpty(NativeControl.HintText)
                && !NativeControl.ShowCharacterCount
                && isClassic;

            if (shouldBoundRow)
            {
                if (!outerGrid.RowDefinitions[0].Height.IsStar)
                {
                    outerGrid.RowDefinitions[0].Height = Microsoft.Maui.GridLength.Star;
                }

                if (border.MinimumHeightRequest != 0)
                {
                    border.MinimumHeightRequest = 0;
                }
            }
            else if (!outerGrid.RowDefinitions[0].Height.IsAuto)
            {
                outerGrid.RowDefinitions[0].Height = Microsoft.Maui.GridLength.Auto;
            }
        }
    }
}
