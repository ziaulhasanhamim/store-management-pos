using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace POSApp.Maui.Services;

public sealed class ConnectionStore
{
    private const string ThemeModeKey = "native.theme_mode";

    private readonly Uri _serverUri;
    private readonly string _serverHost;
    private string? _themeMode;

    public ConnectionStore()
    {
        var raw = BuildConfig.ServerUrl.Trim();
        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            _serverUri = EnsureTrailingSlash(uri);
        }
        else
        {
            _serverUri = new Uri("http://localhost:5168/");
        }

        _serverHost = _serverUri.IsDefaultPort
            ? _serverUri.Host
            : $"{_serverUri.Host}:{_serverUri.Port}";
    }

    public string ServerUrl => BuildConfig.ServerUrl;

    public Uri ServerUri => _serverUri;

    public string ServerHost => _serverHost;

    public string ThemeMode
    {
        get => _themeMode ??= Preferences.Default.Get(ThemeModeKey, "system");
        set
        {
            var normalized = value is "light" or "dark" or "system" ? value : "system";
            _themeMode = normalized;
            Preferences.Default.Set(ThemeModeKey, normalized);
        }
    }

    public AppTheme ResolveAppTheme() => ThemeMode switch
    {
        "light" => AppTheme.Light,
        "dark" => AppTheme.Dark,
        _ => AppTheme.Unspecified
    };

    private static Uri EnsureTrailingSlash(Uri uri)
    {
        var text = uri.ToString();
        return text.EndsWith('/') ? uri : new Uri(text + "/");
    }
}
