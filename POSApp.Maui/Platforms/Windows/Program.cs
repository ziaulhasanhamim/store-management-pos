using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Skia.Windows;

namespace POSApp.Maui.Platforms.Windows;

public sealed class WindowsApp : WindowsSkiaApplication
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args) => WindowsSkiaApplication.Run<WindowsApp>(args);
}
