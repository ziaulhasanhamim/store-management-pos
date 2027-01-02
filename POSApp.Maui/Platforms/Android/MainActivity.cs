using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Skia.Android;
using POSApp.Maui.Services;

namespace POSApp.Maui.Platforms.Android;

[Activity(
    Name = "com.retailpos.app.MainActivity",
    Label = "RetailPOS",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@style/Maui.SplashTheme",
    ConfigurationChanges = HandledConfigurationChanges)]
public sealed class MainActivity : SkiaActivity
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleAuthIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        HandleAuthIntent(intent);
    }

    private static void HandleAuthIntent(Intent? intent)
    {
        var data = intent?.DataString;
        if (!string.IsNullOrEmpty(data) && Uri.TryCreate(data, UriKind.Absolute, out var uri))
        {
            BrowserAuthService.TryHandleCallbackUri(uri);
        }
    }
}
