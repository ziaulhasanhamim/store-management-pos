using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Skia.iOS;

namespace POSApp.Maui.Platforms.iOS;

public sealed class IosApp : IosSkiaApplication
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

public static class Program
{
    public static void Main(string[] args) => IosSkiaApplication.Run<IosApp>(args);
}
