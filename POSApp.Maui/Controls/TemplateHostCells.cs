using System.Runtime.CompilerServices;
using MauiReactor;
using Microsoft.Maui.Controls;

namespace POSApp.Maui.Controls;

/// <summary>
/// Shared helper creating recycled MAUI cell hosts powered by MauiReactor's public
/// <see cref="TemplateHost.Create(VisualNode)"/> API.
/// </summary>
internal static class TemplateHostCells
{
    private static readonly ConditionalWeakTable<Microsoft.Maui.Controls.ContentView, Action> RefreshHolders = new();

    public static Microsoft.Maui.Controls.ContentView CreateCell<T>(
        Func<T, VisualNode?> renderItem,
        Action<Microsoft.Maui.Controls.ContentView>? onCreated = null,
        List<WeakReference<Action>>? liveRefresh = null) where T : class
    {
        var host = new Microsoft.Maui.Controls.ContentView
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        onCreated?.Invoke(host);

        TemplateHost? currentHost = null;
        object? lastBoundItem = null;

        void Bind(bool force)
        {
            var ctx = host.BindingContext;
            if (ctx is null)
            {
                lastBoundItem = null;
                currentHost?.Stop();
                currentHost = null;
                host.Content = null;
                return;
            }

            if (ctx is not T item)
            {
                return;
            }

            if (!force && ReferenceEquals(item, lastBoundItem))
            {
                return;
            }

            lastBoundItem = item;
            currentHost?.Stop();
            currentHost = null;

            var node = renderItem(item);
            if (node is null)
            {
                host.Content = null;
                return;
            }

            var created = (TemplateHost)TemplateHost.Create(node);
            currentHost = created;
            host.Content = created.NativeElement as Microsoft.Maui.Controls.View;
        }

        host.BindingContextChanged += (_, _) => Bind(force: false);

        if (liveRefresh is not null)
        {
            Action refresh = () => Bind(force: true);
            RefreshHolders.AddOrUpdate(host, refresh);
            liveRefresh.Add(new WeakReference<Action>(refresh));
        }

        Bind(force: false);
        return host;
    }

    public static void RefreshLiveCells(List<WeakReference<Action>> liveRefresh)
    {
        for (var i = liveRefresh.Count - 1; i >= 0; i--)
        {
            if (liveRefresh[i].TryGetTarget(out var refresh))
            {
                refresh();
            }
            else
            {
                liveRefresh.RemoveAt(i);
            }
        }
    }
}
