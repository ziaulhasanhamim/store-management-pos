using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Maui.ApplicationModel;
using POSApp.Shared.DTOs;

namespace POSApp.Maui.Services;

/// <summary>
/// Implements RFC 8252 system-browser sign-in with PKCE (S256).
/// Desktop targets listen on an ephemeral loopback TCP port (127.0.0.1:0);
/// Android and iOS receive the callback via the custom URL scheme <c>retailpos://auth/callback</c>.
/// </summary>
public sealed class BrowserAuthService
{
    public const string CustomScheme = "retailpos";
    public const string MobileRedirectUri = "retailpos://auth/callback";
    public const string CallbackPath = "/auth/callback";
    private static readonly TimeSpan FlowTimeout = TimeSpan.FromMinutes(5);

    private static volatile BrowserAuthService? _instance;

    private readonly ConnectionStore _connection;
#if ANDROID || IOS
    private TaskCompletionSource<Uri>? _pendingMobileCallback;
#endif

    public BrowserAuthService(ConnectionStore connection)
    {
        _connection = connection;
        _instance = this;
    }

    public static bool TryHandleCallbackUri(Uri? uri) =>
        _instance?.HandleCallbackUri(uri) ?? false;

    public bool HandleCallbackUri(Uri? uri)
    {
        if (uri is null || !IsMobileCallbackUri(uri))
        {
            return false;
        }

#if ANDROID || IOS
        var tcs = Volatile.Read(ref _pendingMobileCallback);
        return tcs?.TrySetResult(uri) ?? false;
#else
        return false;
#endif
    }

    public async Task<MobileAuthExchangeRequest> AuthorizeAsync(CancellationToken ct = default)
    {
        var codeVerifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(16));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(FlowTimeout);
        var linkedCt = timeoutCts.Token;

#if ANDROID || IOS
        return await AuthorizeMobileAsync(codeVerifier, codeChallenge, state, linkedCt, ct).ConfigureAwait(false);
#else
        return await AuthorizeDesktopLoopbackAsync(codeVerifier, codeChallenge, state, linkedCt, ct).ConfigureAwait(false);
#endif
    }

    private Uri BuildAuthorizeUri(string redirectUri, string codeChallenge, string state)
    {
        var serverBase = _connection.ServerUri.ToString().TrimEnd('/');
        var url =
            $"{serverBase}/account/mobile-login" +
            $"?redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
            $"&code_challenge_method=S256" +
            $"&state={Uri.EscapeDataString(state)}";
        return new Uri(url, UriKind.Absolute);
    }

#if ANDROID || IOS
    private async Task<MobileAuthExchangeRequest> AuthorizeMobileAsync(
        string codeVerifier,
        string codeChallenge,
        string state,
        CancellationToken linkedCt,
        CancellationToken callerCt)
    {
        var tcs = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = Interlocked.Exchange(ref _pendingMobileCallback, tcs);
        previous?.TrySetCanceled();

        try
        {
            var authorizeUri = BuildAuthorizeUri(MobileRedirectUri, codeChallenge, state);
            var opened = await Launcher.Default.OpenAsync(authorizeUri).ConfigureAwait(false);
            if (!opened)
            {
                throw new InvalidOperationException("Could not open the system browser for sign-in.");
            }

            Uri callbackUri;
            try
            {
                callbackUri = await tcs.Task.WaitAsync(linkedCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
            {
                throw new TimeoutException("Browser sign-in timed out. Please try again.");
            }

            var code = ExtractAndValidateCode(callbackUri.Query, state);
            return new MobileAuthExchangeRequest(code, codeVerifier, MobileRedirectUri);
        }
        finally
        {
            Interlocked.CompareExchange(ref _pendingMobileCallback, null, tcs);
        }
    }
#else
    private async Task<MobileAuthExchangeRequest> AuthorizeDesktopLoopbackAsync(
        string codeVerifier,
        string codeChallenge,
        string state,
        CancellationToken linkedCt,
        CancellationToken callerCt)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var redirectUri = $"http://127.0.0.1:{port}{CallbackPath}";
        var authorizeUri = BuildAuthorizeUri(redirectUri, codeChallenge, state);

        await OpenSystemBrowserAsync(authorizeUri).ConfigureAwait(false);

        while (true)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(linkedCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
            {
                throw new TimeoutException("Browser sign-in timed out. Please try again.");
            }

            using (client)
            {
                using var stream = client.GetStream();
                var requestTarget = await ReadHttpRequestTargetAsync(stream, linkedCt).ConfigureAwait(false);
                if (string.IsNullOrEmpty(requestTarget))
                {
                    continue;
                }

                var queryIndex = requestTarget.IndexOf('?');
                var path = queryIndex >= 0 ? requestTarget[..queryIndex] : requestTarget;
                var query = queryIndex >= 0 ? requestTarget[queryIndex..] : string.Empty;

                if (!string.Equals(path, CallbackPath, StringComparison.Ordinal))
                {
                    await WriteHttpResponseAsync(stream, 204, "No Content", string.Empty).ConfigureAwait(false);
                    continue;
                }

                string code;
                try
                {
                    code = ExtractAndValidateCode(query, state);
                }
                catch (Exception ex)
                {
                    await WriteHttpResponseAsync(
                        stream,
                        400,
                        "Bad Request",
                        BuildCallbackHtml(success: false, ex.Message)).ConfigureAwait(false);
                    throw;
                }

                await WriteHttpResponseAsync(
                    stream,
                    200,
                    "OK",
                    BuildCallbackHtml(success: true, "You are signed in to RetailPOS. You can close this tab and return to the app.")).ConfigureAwait(false);

                return new MobileAuthExchangeRequest(code, codeVerifier, redirectUri);
            }
        }
    }

    private static async Task OpenSystemBrowserAsync(Uri authorizeUri)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(authorizeUri.AbsoluteUri);
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    return;
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                var psi = new ProcessStartInfo(authorizeUri.AbsoluteUri) { UseShellExecute = true };
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    return;
                }
            }
        }
        catch
        {
            // Fall through to MAUI Launcher fallback.
        }

        var opened = await Launcher.Default.OpenAsync(authorizeUri).ConfigureAwait(false);
        if (!opened)
        {
            throw new InvalidOperationException("Could not open the system browser for sign-in.");
        }
    }

    private static async Task<string?> ReadHttpRequestTargetAsync(NetworkStream stream, CancellationToken ct)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(5));

        var buffer = new byte[4096];
        var builder = new StringBuilder();
        const int maxBytes = 16 * 1024;
        var total = 0;

        while (total < maxBytes)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }

            if (read == 0)
            {
                break;
            }

            total += read;
            builder.Append(Encoding.ASCII.GetString(buffer, 0, read));

            var text = builder.ToString();
            var lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
            if (lineEnd < 0)
            {
                lineEnd = text.IndexOf('\n');
            }

            if (lineEnd >= 0)
            {
                var requestLine = text[..lineEnd];
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
                {
                    return parts[1];
                }
                return null;
            }
        }

        return null;
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string reasonPhrase, string html)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(html);
        var headers = statusCode == 204
            ? $"HTTP/1.1 {statusCode} {reasonPhrase}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"
            : $"HTTP/1.1 {statusCode} {reasonPhrase}\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {bodyBytes.Length}\r\n\r\n";

        var headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes).ConfigureAwait(false);
        }
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private static string BuildCallbackHtml(bool success, string message)
    {
        var title = success ? "Signed in · RetailPOS" : "Sign-in Error · RetailPOS";
        var heading = success ? "Sign-in complete" : "Could not complete sign-in";
        var borderColor = success ? "#bbf7d0" : "#fecaca";
        var headingColor = success ? "#047857" : "#b91c1c";
        var encodedMessage = WebUtility.HtmlEncode(message);

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>{{title}}</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #f4f6fa; color: #0f172a; display: flex; align-items: center; justify-content: center; min-height: 100vh; margin: 0; padding: 20px; }
                .card { background: #ffffff; border: 1px solid {{borderColor}}; border-radius: 16px; padding: 32px; max-width: 420px; width: 100%; text-align: center; box-shadow: 0 10px 25px rgba(15, 23, 42, 0.06); }
                h1 { font-size: 20px; color: {{headingColor}}; margin: 0 0 8px; }
                p { font-size: 14px; color: #475569; margin: 0; line-height: 1.5; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>{{heading}}</h1>
                <p>{{encodedMessage}}</p>
              </div>
            </body>
            </html>
            """;
    }
#endif

    private static bool IsMobileCallbackUri(Uri uri) =>
        string.Equals(uri.Scheme, CustomScheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, "auth", StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.AbsolutePath, "/callback", StringComparison.Ordinal);

    private static string ExtractAndValidateCode(string query, string expectedState)
    {
        var values = ParseQuery(query);

        if (values.TryGetValue("error", out var err) && !string.IsNullOrWhiteSpace(err))
        {
            throw new InvalidOperationException("Browser sign-in was denied or failed.");
        }

        if (!values.TryGetValue("state", out var actualState) || string.IsNullOrEmpty(actualState))
        {
            throw new InvalidOperationException("Missing sign-in state parameter.");
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expectedState);
        var actualBytes = Encoding.UTF8.GetBytes(actualState);
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new InvalidOperationException("Sign-in state verification failed. Please try again.");
        }

        if (!values.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
        {
            throw new InvalidOperationException("Missing authorization code in callback.");
        }

        return code;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                result[Uri.UnescapeDataString(pair.Replace('+', ' '))] = string.Empty;
            }
            else
            {
                var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
                var value = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                result[key] = value;
            }
        }

        return result;
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
