using System.Net;
using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Drawn.Skia;
using Platform.Maui.Themes.Skia;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.Services;
using Shiny;
#if MACOS
using Microsoft.Maui.Essentials.Skia.MacOS;
using Microsoft.Maui.Platform.Skia.MacOS;
#elif ANDROID
using Microsoft.Maui.Platform.Skia.Android;
#elif IOS
using Microsoft.Maui.Platform.Skia.iOS;
#elif WINDOWS
using Microsoft.Maui.Essentials.Skia.Windows;
using Microsoft.Maui.Platform.Skia.Windows;
#endif

namespace POSApp.Maui;

public static class MauiProgram
{
    public const int SharedClientCount = 19;

    public static MauiApp CreateMauiApp()
    {
        ConfigureStyles();

        var builder = MauiApp.CreateBuilder();

        ConfigurePlatform(builder);
        ConfigureControls(builder);
        ConfigureFonts(builder);
        ConfigureServices(builder.Services);

        return builder.Build();
    }

    private static void ConfigureStyles()
    {
        BrandTheme.ConfigureSkiaTheme();
        _ = BrandTheme.Brand;
    }

    private static void ConfigurePlatform(MauiAppBuilder builder)
    {
#if MACOS
        builder
            .UseMauiAppSkiaMacOS(sp => new App(sp))
            .UseSkiaMacOSEssentials();
#elif ANDROID
        builder.UseMauiAppSkiaAndroid(sp => new App(sp));
#elif IOS
        builder.UseMauiAppSkiaIos(sp => new App(sp));
#elif WINDOWS
        builder
            .UseMauiAppSkiaWindows(sp => new App(sp))
            .UseSkiaWindowsEssentials();
#else
        throw new PlatformNotSupportedException("Unsupported target platform for POSApp.Maui.");
#endif
    }

    private static void ConfigureControls(MauiAppBuilder builder)
    {
        // Mandatory registration order:
        // Host -> Essentials -> MauiReactor -> Skia Themes -> Shiny Controls -> Drawn Skia -> Drawn Controls -> Camera -> Desktop
        builder
            .UseMauiReactor()
            .UseSkiaThemes()
            .UseShinyControls(cfg => cfg.InstallPageOverlayBeforeRender = false)
            .UseDrawnSkia()
            .UseShinyControlsDrawn()
            .UseShinyCameraDrawn()
            .UseShinyDesktop();
    }

    private static void ConfigureFonts(MauiAppBuilder builder)
    {
        builder.ConfigureFonts(fonts =>
        {
            // Register custom fonts placed in Resources/Fonts here.
        });
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Factory-lambda DI registrations only (zero-reflection / AOT-safe for Platform.Maui.Skia)
        services.AddSingleton(_ => new AppBrandConfig(
            AppName: "RetailPOS",
            StoreName: "RetailPOS",
            BadgeText: "POS",
            DefaultServerUrl: BuildConfig.ServerUrl,
            SupportsServicing: false,
            Currency: "BDT",
            PrimaryHex: BrandTheme.PrimaryHex));

        services.AddSingleton(_ => new ConnectionStore());
        services.AddSingleton(_ => new SessionStore());
        services.AddSingleton(_ => new AppDataCache());
        services.AddSingleton(_ => new LocalDraftStore());
        services.AddSingleton(_ => new AppNavigationState());
        PickerOverlayService.Shared = new PickerOverlayService();
        services.AddSingleton(_ => PickerOverlayService.Shared);
        services.AddSingleton(_ => new PosPreferences());
        services.AddSingleton(_ => new PrintCoordinator());
        services.AddSingleton(_ => new SoundFeedbackService());
        services.AddSingleton(_ => new WhatsAppShareService());
        services.AddSingleton(sp => new DeviceEssentials(sp));
        services.AddSingleton(sp => new NativePrintService(sp.GetRequiredService<DeviceEssentials>()));
        services.AddSingleton(_ => new CookieContainer());

        services.AddSingleton(sp => new PersistedCookieHandler(
            sp.GetRequiredService<CookieContainer>(),
            sp.GetRequiredService<SessionStore>(),
            sp.GetRequiredService<ConnectionStore>()));

        services.AddSingleton(sp =>
        {
            var handler = sp.GetRequiredService<PersistedCookieHandler>();
            var connection = sp.GetRequiredService<ConnectionStore>();
            return new HttpClient(handler, disposeHandler: false)
            {
                BaseAddress = connection.ServerUri,
                Timeout = TimeSpan.FromSeconds(45)
            };
        });

        // Core helpers & 10 existing shared clients
        services.AddSingleton(_ => new UserTimeZone(TimeZoneInfo.Local, TimeZoneInfo.Local.Id));
        services.AddSingleton(_ => new ImportActivity());
        services.AddSingleton(sp => new HttpReceivingClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<IReceivingClient>(sp => sp.GetRequiredService<HttpReceivingClient>());
        services.AddSingleton<ISalesClient>(sp => new HttpSalesClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IImportClient>(sp => new HttpImportClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IDraftClient>(sp => new HttpDraftClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IMoneyEntryClient>(sp => new HttpMoneyEntryClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IStockTakeClient>(sp => new HttpStockTakeClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IStockAdjustmentClient>(sp => new HttpStockAdjustmentClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IAttributeDefinitionClient>(sp => new HttpAttributeDefinitionClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IPaymentClearingClient>(sp => new HttpPaymentClearingClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IDeliveryClearingClient>(sp => new HttpDeliveryClearingClient(sp.GetRequiredService<HttpReceivingClient>()));

        // 9 Wave 1 native clients (RetailPOS does NOT include Servicing)
        services.AddSingleton<IAuthClient>(sp => new HttpAuthClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<IDashboardClient>(sp => new HttpDashboardClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<ICatalogClient>(sp => new HttpCatalogClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<ICashDrawerClient>(sp => new HttpCashDrawerClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<ICustomerDirectoryClient>(sp => new HttpCustomerDirectoryClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<ISupplierDirectoryClient>(sp => new HttpSupplierDirectoryClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IReportsClient>(sp => new HttpReportsClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IFinanceBookClient>(sp => new HttpFinanceBookClient(sp.GetRequiredService<HttpReceivingClient>()));
        services.AddSingleton<IAdminClient>(sp => new HttpAdminClient(sp.GetRequiredService<HttpReceivingClient>()));

        // Persistent session coordinator
        services.AddSingleton(sp => new BrowserAuthService(sp.GetRequiredService<ConnectionStore>()));
        services.AddSingleton(sp => new SessionController(
            sp.GetRequiredService<IAuthClient>(),
            sp.GetRequiredService<BrowserAuthService>(),
            sp.GetRequiredService<HttpReceivingClient>(),
            sp.GetRequiredService<PersistedCookieHandler>(),
            sp.GetRequiredService<SessionStore>(),
            sp.GetRequiredService<AppDataCache>(),
            sp.GetRequiredService<AppNavigationState>()));
    }
}
