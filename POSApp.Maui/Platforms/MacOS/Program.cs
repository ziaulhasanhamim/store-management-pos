using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Skia;
using Microsoft.Maui.Platform.Skia.MacOS;
using SkiaSharp;

namespace POSApp.Maui.Platforms.MacOS;

public sealed class MacApp : MacSkiaApplication
{
    protected override void OnStarted()
    {
        var snapshotPath = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT");
        var widthEnv = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_WIDTH");
        var heightEnv = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_HEIGHT");

        double? targetWidth = double.TryParse(widthEnv, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedW) && parsedW > 0 ? parsedW : null;
        double? targetHeight = double.TryParse(heightEnv, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedH) && parsedH > 0 ? parsedH : null;

        if (targetWidth.HasValue || targetHeight.HasValue)
        {
            Dispatcher.GetForCurrentThread()?.DispatchDelayed(TimeSpan.FromMilliseconds(400), () =>
            {
                if (Windows.FirstOrDefault() is Microsoft.Maui.Controls.Window win)
                {
                    if (targetWidth.HasValue) win.Width = targetWidth.Value;
                    if (targetHeight.HasValue) win.Height = targetHeight.Value;
                }
            });
        }

        if (string.IsNullOrEmpty(snapshotPath))
        {
            return;
        }

        var exitAfter = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_EXIT") == "1";
        Dispatcher.GetForCurrentThread()?.DispatchDelayed(TimeSpan.FromSeconds(2.2), () =>
        {
            if (Windows.FirstOrDefault()?.Handler?.PlatformView is not SkiaRoot root)
            {
                Console.Error.WriteLine("[snapshot] SkiaRoot not ready.");
                if (exitAfter)
                {
                    Environment.Exit(1);
                }
                return;
            }

            using var image = root.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(snapshotPath, data.ToArray());
            Console.WriteLine($"Snapshot written to {snapshotPath}");

            if (exitAfter)
            {
                AppKit.NSApplication.SharedApplication.Terminate(AppKit.NSApplication.SharedApplication);
            }
        });
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

public static class Program
{
    public static void Main(string[] args) => MacSkiaApplication.Run<MacApp>(args);
}
