using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Platform.Skia;
using Platform.Maui.Themes;
using SkiaSharp;

namespace POSApp.Maui.Resources.Styles;

public static class BrandTheme
{
    public const string PrimaryHex = "#2563EB";
    public const string PrimaryHoverHex = "#1D4ED8";
    public const string SidebarAccentHex = "#3B82F6";

    public const double CardRadius = 16;
    public const double TileRadius = 12;
    public const double ControlRadius = 10;
    public const double ChipRadius = 8;

    public static MauiTheme Brand { get; } = MauiThemes.Register(MauiThemes.Create(new ThemeOptions
    {
        Id = "retail-pos",
        Name = "RetailPOS",
        Description = "Calm, neutral-first cobalt retail command theme for RetailPOS.",
        BasedOn = MauiThemes.Fluent,
        Primary = Color.FromArgb(PrimaryHex),
        SurfaceTint = 0.03,
        CornerRadius = (int)ControlRadius,
        FontFamily = ThemeFonts.Inter,
        EmphasisFontFamily = ThemeFonts.InterSemiBold
    }));

    public static bool IsDark =>
        Application.Current?.RequestedTheme != AppTheme.Light;

    // Core Surfaces
    public static Color WindowBackground => IsDark ? Color.FromArgb("#090D16") : Color.FromArgb("#F4F6FA");
    public static Color SidebarBackground => IsDark ? Color.FromArgb("#060911") : Color.FromArgb("#0F172A");
    public static Color SidebarBorder => IsDark ? Color.FromArgb("#162032") : Color.FromArgb("#1E293B");
    public static Color SidebarHover => Color.FromArgb("#111B2E");
    public static Color SidebarMutedText => Color.FromArgb("#94A3B8");
    public static Color SidebarActiveSurface => Color.FromArgb("#172554");
    public static Color SidebarActiveIndicator => Color.FromArgb(SidebarAccentHex);

    public static Color CardSurface => IsDark ? Color.FromArgb("#111827") : Color.FromArgb("#FFFFFF");
    public static Color CardSurfaceElevated => IsDark ? Color.FromArgb("#172033") : Color.FromArgb("#FFFFFF");
    public static Color CardElevated => IsDark ? Color.FromArgb("#162032") : Color.FromArgb("#F8FAFC");
    public static Color CardBorder => IsDark ? Color.FromArgb("#1F2B3D") : Color.FromArgb("#E2E8F0");
    public static Color SurfaceSubtle => IsDark ? Color.FromArgb("#1A2436") : Color.FromArgb("#EEF2F7");
    public static Color ImageOutline => IsDark ? Color.FromArgb("#1AFFFFFF") : Color.FromArgb("#1A000000");

    // Typography (WCAG AA contrast on both dark and light surfaces)
    public static Color TextPrimary => IsDark ? Color.FromArgb("#F8FAFC") : Color.FromArgb("#0F172A");
    public static Color TextSecondary => IsDark ? Color.FromArgb("#CBD5E1") : Color.FromArgb("#475569");
    public static Color TextMuted => IsDark ? Color.FromArgb("#94A3B8") : Color.FromArgb("#5B6779");

    // Brand Primary
    public static Color Primary => Color.FromArgb(PrimaryHex);
    public static Color PrimaryHover => Color.FromArgb(PrimaryHoverHex);
    public static Color PrimarySoft => IsDark ? Color.FromArgb("#172554") : Color.FromArgb("#EFF6FF");
    public static Color PrimarySoftBorder => IsDark ? Color.FromArgb("#1E3A8A") : Color.FromArgb("#BFDBFE");
    public static Color PrimarySoftFg => IsDark ? Color.FromArgb("#93C5FD") : Color.FromArgb("#1D4ED8");
    public static Color PrimaryText => PrimarySoftFg;

    // Semantic: Success
    public static Color Success => IsDark ? Color.FromArgb("#6EE7B7") : Color.FromArgb("#047857");
    public static Color SuccessSoft => IsDark ? Color.FromArgb("#052E16") : Color.FromArgb("#ECFDF5");
    public static Color SuccessSoftBorder => IsDark ? Color.FromArgb("#065F46") : Color.FromArgb("#A7F3D0");
    public static Color SuccessSoftFg => IsDark ? Color.FromArgb("#6EE7B7") : Color.FromArgb("#047857");

    // Semantic: Warning
    public static Color Warning => IsDark ? Color.FromArgb("#FCD34D") : Color.FromArgb("#B45309");
    public static Color WarningSoft => IsDark ? Color.FromArgb("#3B2406") : Color.FromArgb("#FFFBEB");
    public static Color WarningSoftBorder => IsDark ? Color.FromArgb("#78350F") : Color.FromArgb("#FDE68A");
    public static Color WarningSoftFg => IsDark ? Color.FromArgb("#FCD34D") : Color.FromArgb("#B45309");

    // Semantic: Danger
    public static Color Danger => IsDark ? Color.FromArgb("#FCA5A5") : Color.FromArgb("#B91C1C");
    public static Color DangerSoft => IsDark ? Color.FromArgb("#450A0A") : Color.FromArgb("#FEF2F2");
    public static Color DangerSoftBorder => IsDark ? Color.FromArgb("#7F1D1D") : Color.FromArgb("#FECACA");
    public static Color DangerSoftFg => IsDark ? Color.FromArgb("#FCA5A5") : Color.FromArgb("#B91C1C");

    // Semantic: Sky (locked server / live indicator)
    public static Color Info => IsDark ? Color.FromArgb("#7DD3FC") : Color.FromArgb("#0369A1");
    public static Color SkySoft => IsDark ? Color.FromArgb("#082F49") : Color.FromArgb("#F0F9FF");
    public static Color SkySoftBorder => IsDark ? Color.FromArgb("#0C4A6E") : Color.FromArgb("#BAE6FD");
    public static Color SkySoftFg => IsDark ? Color.FromArgb("#7DD3FC") : Color.FromArgb("#0369A1");

    public static void ConfigureSkiaTheme()
    {
        SkiaTheme.Light = SkiaTheme.Light with
        {
            Background = SKColor.Parse("#F4F6FA"),
            Surface = SKColor.Parse("#FFFFFF"),
            SurfaceVariant = SKColor.Parse("#EEF2F7"),
            OnSurface = SKColor.Parse("#0F172A"),
            OnSurfaceMuted = SKColor.Parse("#5B6779"),
            Outline = SKColor.Parse("#E2E8F0"),
            Primary = SKColor.Parse(PrimaryHex),
            OnPrimary = SKColors.White,
            PrimaryContainer = SKColor.Parse("#EFF6FF"),
            Error = SKColor.Parse("#B91C1C"),
            CornerRadius = (float)ControlRadius
        };

        SkiaTheme.Dark = SkiaTheme.Dark with
        {
            Background = SKColor.Parse("#090D16"),
            Surface = SKColor.Parse("#111827"),
            SurfaceVariant = SKColor.Parse("#172033"),
            OnSurface = SKColor.Parse("#F8FAFC"),
            OnSurfaceMuted = SKColor.Parse("#94A3B8"),
            Outline = SKColor.Parse("#1F2B3D"),
            Primary = SKColor.Parse(PrimaryHex),
            OnPrimary = SKColors.White,
            PrimaryContainer = SKColor.Parse("#172554"),
            Error = SKColor.Parse("#FCA5A5"),
            CornerRadius = (float)ControlRadius
        };
    }

    public static void Apply(Application app, string themeMode)
    {
        MauiThemes.Apply(Brand, app);
        ApplyMode(themeMode);
    }

    public static void ApplyMode(string mode)
    {
        if (Application.Current is null)
        {
            return;
        }

        Application.Current.UserAppTheme = mode switch
        {
            "light" => AppTheme.Light,
            "dark" => AppTheme.Dark,
            _ => AppTheme.Unspecified
        };
    }
}
