using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.Communication;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Networking;

namespace POSApp.Maui.Services;

public sealed record DeviceDiagnosticsInfo(
    string AppVersion,
    string DeviceModel,
    string DevicePlatform,
    string DeviceIdiom,
    string ConnectionSummary);

/// <summary>
/// Lazy wrapper over MAUI / Skia Essentials services.
/// Never captures static facades during DI setup (Skia Essentials rebinds them after builder.Build()).
/// </summary>
public sealed class DeviceEssentials(IServiceProvider services)
{
    private readonly object _sync = new();
    private Action<bool, string>? _connectivityChanged;
    private bool _connectivityHooked;
    private IConnectivity? _hookedConnectivity;

    private IConnectivity? TryGetConnectivity()
    {
        try
        {
            return services.GetService<IConnectivity>() ?? Connectivity.Current;
        }
        catch
        {
            return null;
        }
    }

    public NetworkAccess NetworkAccess
    {
        get
        {
            try
            {
                return TryGetConnectivity()?.NetworkAccess ?? NetworkAccess.Unknown;
            }
            catch
            {
                return NetworkAccess.Unknown;
            }
        }
    }

    public bool IsOnline
    {
        get
        {
            var access = NetworkAccess;
            return access is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet or NetworkAccess.Unknown;
        }
    }

    public string ConnectionStatusLabel => NetworkAccess switch
    {
        NetworkAccess.Internet => "Online",
        NetworkAccess.ConstrainedInternet => "Limited",
        NetworkAccess.Local => "Local only",
        NetworkAccess.None => "Offline",
        _ => "Online"
    };

    public string ConnectionProfilesSummary
    {
        get
        {
            try
            {
                var profiles = TryGetConnectivity()?.ConnectionProfiles;
                if (profiles is null)
                {
                    return "Unknown";
                }

                var names = profiles
                    .Where(p => p != ConnectionProfile.Unknown)
                    .Select(p => p.ToString())
                    .Distinct()
                    .ToList();

                return names.Count > 0 ? string.Join(", ", names) : "None";
            }
            catch
            {
                return "Unknown";
            }
        }
    }

    public event Action<bool, string>? ConnectivityChanged
    {
        add
        {
            if (value is null) return;
            lock (_sync)
            {
                _connectivityChanged += value;
                if (!_connectivityHooked)
                {
                    var conn = TryGetConnectivity();
                    if (conn is not null)
                    {
                        try
                        {
                            conn.ConnectivityChanged += OnNativeConnectivityChanged;
                            _hookedConnectivity = conn;
                            _connectivityHooked = true;
                        }
                        catch
                        {
                            _hookedConnectivity = null;
                            _connectivityHooked = false;
                        }
                    }
                }
            }
        }
        remove
        {
            if (value is null) return;
            lock (_sync)
            {
                _connectivityChanged -= value;
                if (_connectivityChanged is null && _connectivityHooked)
                {
                    try
                    {
                        if (_hookedConnectivity is not null)
                        {
                            _hookedConnectivity.ConnectivityChanged -= OnNativeConnectivityChanged;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        _hookedConnectivity = null;
                        _connectivityHooked = false;
                    }
                }
            }
        }
    }

    private void OnNativeConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        Action<bool, string>? handlers;
        lock (_sync)
        {
            handlers = _connectivityChanged;
        }
        if (handlers is null) return;

        var online = e.NetworkAccess is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet or NetworkAccess.Unknown;
        var label = e.NetworkAccess switch
        {
            NetworkAccess.Internet => "Online",
            NetworkAccess.ConstrainedInternet => "Limited",
            NetworkAccess.Local => "Local only",
            NetworkAccess.None => "Offline",
            _ => "Online"
        };
        handlers.Invoke(online, label);
    }

    public async Task<bool> CopyTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            var clipboard = services.GetService<IClipboard>() ?? Clipboard.Default;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Shares text using native share sheet when available. Returns true if shared, false if it fell back to clipboard copy.
    /// </summary>
    public async Task<bool> ShareTextAsync(string title, string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            var share = services.GetService<IShare>() ?? Share.Default;
            await share.RequestAsync(new ShareTextRequest
            {
                Title = title,
                Text = text
            });
            return true;
        }
        catch
        {
            await CopyTextAsync(text);
            return false;
        }
    }

    /// <summary>
    /// Writes exported bytes to the app cache directory and opens the native share sheet.
    /// Falls back to clipboard copy for text-based formats when file sharing is unavailable.
    /// </summary>
    public async Task<bool> SaveAndShareFileAsync(string fileName, byte[] bytes, string? title = null)
    {
        if (bytes.Length == 0 || string.IsNullOrWhiteSpace(fileName)) return false;
        try
        {
            var safeName = Path.GetFileName(fileName);
            var cacheDir = Microsoft.Maui.Storage.FileSystem.CacheDirectory;
            var fullPath = Path.Combine(cacheDir, safeName);
            await File.WriteAllBytesAsync(fullPath, bytes);
            try
            {
                var share = services.GetService<IShare>() ?? Share.Default;
                await share.RequestAsync(new ShareFileRequest
                {
                    Title = title ?? safeName,
                    File = new ShareFile(fullPath)
                });
                return true;
            }
            catch
            {
                if (safeName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                    || safeName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || safeName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    await CopyTextAsync(System.Text.Encoding.UTF8.GetString(bytes));
                }
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public void HapticClick()
    {
        try
        {
            var haptic = services.GetService<IHapticFeedback>() ?? HapticFeedback.Default;
            if (haptic.IsSupported)
            {
                haptic.Perform(HapticFeedbackType.Click);
            }
        }
        catch
        {
        }
    }

    public void HapticLongPress()
    {
        try
        {
            var haptic = services.GetService<IHapticFeedback>() ?? HapticFeedback.Default;
            if (haptic.IsSupported)
            {
                haptic.Perform(HapticFeedbackType.LongPress);
            }
        }
        catch
        {
        }
    }

    public async Task<bool> OpenUrlAsync(Uri uri)
    {
        try
        {
            var browser = services.GetService<IBrowser>() ?? Browser.Default;
            return await browser.OpenAsync(uri, BrowserLaunchMode.SystemPreferred);
        }
        catch
        {
            try
            {
                var launcher = services.GetService<ILauncher>() ?? Launcher.Default;
                return await launcher.OpenAsync(uri);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool DialPhone(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return false;
        try
        {
            var dialer = services.GetService<IPhoneDialer>() ?? PhoneDialer.Default;
            if (!dialer.IsSupported)
            {
                return false;
            }
            dialer.Open(phone.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    public DeviceDiagnosticsInfo GetDiagnostics()
    {
        var appVersion = "1.0.0";
        var model = "Unknown";
        var platform = "Unknown";
        var idiom = "Desktop";

        try
        {
            var appInfo = services.GetService<IAppInfo>() ?? AppInfo.Current;
            appVersion = $"{appInfo.VersionString} ({appInfo.BuildString})";
        }
        catch
        {
        }

        try
        {
            var deviceInfo = services.GetService<IDeviceInfo>() ?? DeviceInfo.Current;
            var mfg = string.IsNullOrWhiteSpace(deviceInfo.Manufacturer) ? "" : $"{deviceInfo.Manufacturer} ";
            model = string.IsNullOrWhiteSpace(deviceInfo.Model) ? deviceInfo.Name : $"{mfg}{deviceInfo.Model}";
            platform = $"{deviceInfo.Platform} {deviceInfo.VersionString}";
            idiom = deviceInfo.Idiom.ToString();
        }
        catch
        {
        }

        var summary = $"{ConnectionStatusLabel} ({ConnectionProfilesSummary})";
        return new DeviceDiagnosticsInfo(appVersion, model, platform, idiom, summary);
    }
}
