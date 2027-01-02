using System.Net;

namespace POSApp.Maui.Services;

public sealed class PersistedCookieHandler : DelegatingHandler
{
    private readonly CookieContainer _cookies;
    private readonly SessionStore _sessionStore;
    private readonly Uri _serverUri;
    private readonly object _hydrateGate = new();
    private bool _hydrated;

    public PersistedCookieHandler(
        CookieContainer cookies,
        SessionStore sessionStore,
        ConnectionStore connection)
        : base(new SocketsHttpHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
    {
        _cookies = cookies;
        _sessionStore = sessionStore;
        _serverUri = connection.ServerUri;
    }

    public Action? OnUnauthorized { get; set; }

    public void ClearCookies()
    {
        lock (_hydrateGate)
        {
            _hydrated = true;
        }

        try
        {
            foreach (Cookie cookie in _cookies.GetAllCookies())
            {
                cookie.Expired = true;
            }
        }
        catch
        {
            // Ignore container expiration errors.
        }

        _sessionStore.SaveCookies([]);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        EnsureHydrated();

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.Headers.Contains("Set-Cookie"))
        {
            PersistCurrentCookies();
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized && !IsLoginRequest(request.RequestUri))
        {
            OnUnauthorized?.Invoke();
        }

        return response;
    }

    private void EnsureHydrated()
    {
        lock (_hydrateGate)
        {
            if (_hydrated)
            {
                return;
            }

            _hydrated = true;
            var saved = _sessionStore.LoadCookies();
            var now = DateTimeOffset.UtcNow;

            foreach (var item in saved)
            {
                if (item.ExpiresUtc.HasValue && item.ExpiresUtc.Value <= now)
                {
                    continue;
                }

                try
                {
                    var cookie = new Cookie(item.Name, item.Value, item.Path)
                    {
                        Secure = item.Secure,
                        HttpOnly = item.HttpOnly
                    };

                    if (!string.IsNullOrWhiteSpace(item.Domain))
                    {
                        cookie.Domain = item.Domain;
                    }
                    else
                    {
                        cookie.Domain = _serverUri.Host;
                    }

                    if (item.ExpiresUtc.HasValue)
                    {
                        cookie.Expires = item.ExpiresUtc.Value.UtcDateTime;
                    }

                    _cookies.Add(_serverUri, cookie);
                }
                catch
                {
                    // Skip malformed persisted cookies.
                }
            }
        }
    }

    private void PersistCurrentCookies()
    {
        try
        {
            var active = _cookies.GetAllCookies().Cast<Cookie>().ToList();
            _sessionStore.SaveCookies(active);
        }
        catch
        {
            // Ignore persistence errors.
        }
    }

    private static bool IsLoginRequest(Uri? uri)
    {
        if (uri is null)
        {
            return false;
        }

        var text = uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString;
        return text.Contains("api/auth/login", StringComparison.OrdinalIgnoreCase)
            || text.Contains("api/auth/mobile-exchange", StringComparison.OrdinalIgnoreCase);
    }
}
