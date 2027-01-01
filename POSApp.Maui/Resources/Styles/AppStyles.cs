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

    private sealed record ThemePalette(
        Color WindowBackground,
        Color SidebarBackground,
        Color SidebarBorder,
        Color CardSurface,
        Color CardSurfaceElevated,
        Color CardElevated,
        Color CardBorder,
        Color SurfaceSubtle,
        Color ImageOutline,
        Color TextPrimary,
        Color TextSecondary,
        Color TextMuted,
        Color PrimarySoft,
        Color PrimarySoftBorder,
        Color PrimarySoftFg,
        Color Success,
        Color SuccessSoft,
        Color SuccessSoftBorder,
        Color SuccessSoftFg,
        Color Warning,
        Color WarningSoft,
        Color WarningSoftBorder,
        Color WarningSoftFg,
        Color Danger,
        Color DangerSoft,
        Color DangerSoftBorder,
        Color DangerSoftFg,
        Color Info,
        Color SkySoft,
        Color SkySoftBorder,
        Color SkySoftFg);

    private static readonly ThemePalette LightPalette = new(
        WindowBackground: Color.FromArgb("#F4F6FA"),
        SidebarBackground: Color.FromArgb("#0F172A"),
        SidebarBorder: Color.FromArgb("#1E293B"),
        CardSurface: Color.FromArgb("#FFFFFF"),
        CardSurfaceElevated: Color.FromArgb("#FFFFFF"),
        CardElevated: Color.FromArgb("#F8FAFC"),
        CardBorder: Color.FromArgb("#E2E8F0"),
        SurfaceSubtle: Color.FromArgb("#EEF2F7"),
        ImageOutline: Color.FromArgb("#1A000000"),
        TextPrimary: Color.FromArgb("#0F172A"),
        TextSecondary: Color.FromArgb("#475569"),
        TextMuted: Color.FromArgb("#5B6779"),
        PrimarySoft: Color.FromArgb("#EFF6FF"),
        PrimarySoftBorder: Color.FromArgb("#BFDBFE"),
        PrimarySoftFg: Color.FromArgb("#1D4ED8"),
        Success: Color.FromArgb("#047857"),
        SuccessSoft: Color.FromArgb("#ECFDF5"),
        SuccessSoftBorder: Color.FromArgb("#A7F3D0"),
        SuccessSoftFg: Color.FromArgb("#047857"),
        Warning: Color.FromArgb("#B45309"),
        WarningSoft: Color.FromArgb("#FFFBEB"),
        WarningSoftBorder: Color.FromArgb("#FDE68A"),
        WarningSoftFg: Color.FromArgb("#B45309"),
        Danger: Color.FromArgb("#B91C1C"),
        DangerSoft: Color.FromArgb("#FEF2F2"),
        DangerSoftBorder: Color.FromArgb("#FECACA"),
        DangerSoftFg: Color.FromArgb("#B91C1C"),
        Info: Color.FromArgb("#0369A1"),
        SkySoft: Color.FromArgb("#F0F9FF"),
        SkySoftBorder: Color.FromArgb("#BAE6FD"),
        SkySoftFg: Color.FromArgb("#0369A1"));

    private static readonly ThemePalette DarkPalette = new(
        WindowBackground: Color.FromArgb("#090D16"),
        SidebarBackground: Color.FromArgb("#060911"),
        SidebarBorder: Color.FromArgb("#162032"),
        CardSurface: Color.FromArgb("#111827"),
        CardSurfaceElevated: Color.FromArgb("#172033"),
        CardElevated: Color.FromArgb("#162032"),
        CardBorder: Color.FromArgb("#1F2B3D"),
        SurfaceSubtle: Color.FromArgb("#1A2436"),
        ImageOutline: Color.FromArgb("#1AFFFFFF"),
        TextPrimary: Color.FromArgb("#F8FAFC"),
        TextSecondary: Color.FromArgb("#CBD5E1"),
        TextMuted: Color.FromArgb("#94A3B8"),
        PrimarySoft: Color.FromArgb("#172554"),
        PrimarySoftBorder: Color.FromArgb("#1E3A8A"),
        PrimarySoftFg: Color.FromArgb("#93C5FD"),
        Success: Color.FromArgb("#6EE7B7"),
        SuccessSoft: Color.FromArgb("#052E16"),
        SuccessSoftBorder: Color.FromArgb("#065F46"),
        SuccessSoftFg: Color.FromArgb("#6EE7B7"),
        Warning: Color.FromArgb("#FCD34D"),
        WarningSoft: Color.FromArgb("#3B2406"),
        WarningSoftBorder: Color.FromArgb("#78350F"),
        WarningSoftFg: Color.FromArgb("#FCD34D"),
        Danger: Color.FromArgb("#FCA5A5"),
        DangerSoft: Color.FromArgb("#450A0A"),
        DangerSoftBorder: Color.FromArgb("#7F1D1D"),
        DangerSoftFg: Color.FromArgb("#FCA5A5"),
        Info: Color.FromArgb("#7DD3FC"),
        SkySoft: Color.FromArgb("#082F49"),
        SkySoftBorder: Color.FromArgb("#0C4A6E"),
        SkySoftFg: Color.FromArgb("#7DD3FC"));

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
        Application.Current?.RequestedTheme == AppTheme.Dark;

    private static ThemePalette Active => IsDark ? DarkPalette : LightPalette;

    // Theme-invariant cached colors (zero hex parsing after startup)
    public static Color Primary { get; } = Color.FromArgb(PrimaryHex);
    public static Color PrimaryHover { get; } = Color.FromArgb(PrimaryHoverHex);
    public static Color OnPrimary { get; } = Color.FromArgb("#FFFFFF");
    public static Color OnSidebar { get; } = Color.FromArgb("#FFFFFF");
    public static Color SidebarHover { get; } = Color.FromArgb("#111B2E");
    public static Color SidebarMutedText { get; } = Color.FromArgb("#94A3B8");
    public static Color SidebarActiveSurface { get; } = Color.FromArgb("#172554");
    public static Color SidebarActiveIndicator { get; } = Color.FromArgb(SidebarAccentHex);
    public static Color SidebarActiveChipBg { get; } = Color.FromArgb("#1E3A8A");
    public static Color SidebarChipBg { get; } = Color.FromArgb("#162032");
    public static Color SidebarLogoBg { get; } = Color.FromArgb("#1E293B");
    public static Color SidebarInactiveText { get; } = Color.FromArgb("#CBD5E1");
    public static Color SidebarDangerBg { get; } = Color.FromArgb("#450A0A");
    public static Color SidebarDangerFg { get; } = Color.FromArgb("#FCA5A5");

    // Dark checkout bar (light mode) & pure-white scanner label / invoice paper preview tokens
    public static Color CheckoutStripBg { get; } = Color.FromArgb("#0F172A");
    public static Color CheckoutStripBorder { get; } = Color.FromArgb("#1E293B");
    public static Color LabelPaperBg { get; } = Color.FromArgb("#FFFFFF");
    public static Color LabelInkPrimary { get; } = Color.FromArgb("#0F172A");
    public static Color LabelInkAccent { get; } = Color.FromArgb("#1D4ED8");
    public static Color PaperBorder { get; } = Color.FromArgb("#CBD5E1");
    public static Color PaperRule { get; } = Color.FromArgb("#E2E8F0");
    public static Color PaperRuleDark { get; } = Color.FromArgb("#0F172A");
    public static Color PaperInk { get; } = Color.FromArgb("#0F172A");
    public static Color PaperInkMuted { get; } = Color.FromArgb("#475569");
    public static Color PaperInkLight { get; } = Color.FromArgb("#64748B");
    public static Color PaperAccent { get; } = Color.FromArgb("#0284C7");
    public static Color PaperAccentRule { get; } = Color.FromArgb("#38BDF8");
    public static Color PaperAccentBg { get; } = Color.FromArgb("#F0F9FF");
    public static Color PaperAccentBorder { get; } = Color.FromArgb("#BAE6FD");
    public static Color PaperSuccess { get; } = Color.FromArgb("#047857");
    public static Color PaperWarn { get; } = Color.FromArgb("#B45309");
    public static Color PaperDanger { get; } = Color.FromArgb("#B91C1C");
    public static Color PaperDangerBg { get; } = Color.FromArgb("#FEF2F2");
    public static Color PaperDangerBorder { get; } = Color.FromArgb("#FCA5A5");
    public static Color PaperZebra { get; } = Color.FromArgb("#F8FAFC");

    // Core Surfaces
    public static Color WindowBackground => Active.WindowBackground;
    public static Color SidebarBackground => Active.SidebarBackground;
    public static Color SidebarBorder => Active.SidebarBorder;

    public static Color CardSurface => Active.CardSurface;
    public static Color CardSurfaceElevated => Active.CardSurfaceElevated;
    public static Color CardElevated => Active.CardElevated;
    public static Color CardBorder => Active.CardBorder;
    public static Color SurfaceSubtle => Active.SurfaceSubtle;
    public static Color ImageOutline => Active.ImageOutline;

    // Typography (WCAG AA contrast on both dark and light surfaces)
    public static Color TextPrimary => Active.TextPrimary;
    public static Color TextSecondary => Active.TextSecondary;
    public static Color TextMuted => Active.TextMuted;

    // Brand Primary
    public static Color PrimarySoft => Active.PrimarySoft;
    public static Color PrimarySoftBorder => Active.PrimarySoftBorder;
    public static Color PrimarySoftFg => Active.PrimarySoftFg;
    public static Color PrimaryText => Active.PrimarySoftFg;

    // Semantic: Success
    public static Color Success => Active.Success;
    public static Color SuccessSoft => Active.SuccessSoft;
    public static Color SuccessSoftBorder => Active.SuccessSoftBorder;
    public static Color SuccessSoftFg => Active.SuccessSoftFg;

    // Semantic: Warning
    public static Color Warning => Active.Warning;
    public static Color WarningSoft => Active.WarningSoft;
    public static Color WarningSoftBorder => Active.WarningSoftBorder;
    public static Color WarningSoftFg => Active.WarningSoftFg;

    // Semantic: Danger
    public static Color Danger => Active.Danger;
    public static Color DangerSoft => Active.DangerSoft;
    public static Color DangerSoftBorder => Active.DangerSoftBorder;
    public static Color DangerSoftFg => Active.DangerSoftFg;

    // Semantic: Sky (locked server / live indicator)
    public static Color Info => Active.Info;
    public static Color SkySoft => Active.SkySoft;
    public static Color SkySoftBorder => Active.SkySoftBorder;
    public static Color SkySoftFg => Active.SkySoftFg;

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
