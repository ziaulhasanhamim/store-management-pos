using MauiReactor;

namespace POSApp.Maui.Controls;

[Scaffold(typeof(Shiny.Maui.Controls.SkeletonView))]
partial class SkeletonView
{
    protected override void OnAddChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && childControl is Microsoft.Maui.Controls.View view)
        {
            NativeControl.Content = view;
        }
        else
        {
            base.OnAddChild(widget, childControl);
        }
    }

    protected override void OnRemoveChild(VisualNode widget, Microsoft.Maui.Controls.BindableObject childControl)
    {
        if (NativeControl is not null && ReferenceEquals(NativeControl.Content, childControl))
        {
            NativeControl.Content = null;
        }
        else
        {
            base.OnRemoveChild(widget, childControl);
        }
    }
}
