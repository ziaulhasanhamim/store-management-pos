namespace POSApp.Maui.Services;

public sealed record AppBrandConfig(
    string AppName,
    string StoreName,
    string BadgeText,
    string DefaultServerUrl,
    bool SupportsServicing,
    string Currency,
    string PrimaryHex);
