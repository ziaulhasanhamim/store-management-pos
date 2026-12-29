using POSApp.Maui.Components;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using MauiReactor;
using Microsoft.Extensions.DependencyInjection;

namespace POSApp.Maui;

public sealed class App : ReactorApplication<AppShell>
{
    public App(IServiceProvider services) : base(services)
    {
        var connection = services.GetRequiredService<ConnectionStore>();
        BrandTheme.Apply(this, connection.ThemeMode);
    }
}
