using Android.App;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Skia.Android;

namespace POSApp.Maui.Platforms.Android;

[Activity(
    Label = "RetailPOS",
    MainLauncher = true,
    Exported = true,
    Theme = "@style/Maui.SplashTheme",
    ConfigurationChanges = HandledConfigurationChanges)]
public sealed class MainActivity : SkiaActivity
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
