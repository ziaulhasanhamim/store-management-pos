using POSApp.Maui.Components;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using MauiReactor;
using Microsoft.Extensions.DependencyInjection;

namespace POSApp.Maui;

public sealed class App : ReactorApplication<AppShell>
{
    private static bool _diagnosticsWired;

    public App(IServiceProvider services) : base(services)
    {
        if (!_diagnosticsWired)
        {
            _diagnosticsWired = true;
            Microsoft.Maui.Platform.Skia.SkiaDiagnostics.UnhandledException += (_, e) =>
                Console.Error.WriteLine($"[skia-unhandled] {e.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                Console.Error.WriteLine($"[unobserved-task] {e.Exception}");
                e.SetObserved();
            };
        }

        var connection = services.GetRequiredService<ConnectionStore>();
        BrandTheme.Apply(this, connection.ThemeMode);
    }

    protected override Microsoft.Maui.Controls.Window CreateWindow(Microsoft.Maui.IActivationState? activationState)
    {
        var window = base.CreateWindow(activationState);
        window.Width = double.TryParse(Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_WIDTH"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) && w > 0 ? w : 1280;
        window.Height = double.TryParse(Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_HEIGHT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0 ? h : 820;
        window.MinimumWidth = 360;
        window.MinimumHeight = 560;
        return window;
    }
}
