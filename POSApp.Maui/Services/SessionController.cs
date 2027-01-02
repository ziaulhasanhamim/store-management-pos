using POSApp.Shared.DTOs;
using POSApp.Shared.Services;

namespace POSApp.Maui.Services;

public sealed class SessionController
{
    private readonly IAuthClient _authClient;
    private readonly BrowserAuthService _browserAuth;
    private readonly HttpReceivingClient _receivingClient;
    private readonly PersistedCookieHandler _cookieHandler;
    private readonly SessionStore _sessionStore;
    private readonly AppDataCache _cache;
    private readonly AppNavigationState _navState;
    private readonly object _gate = new();

    private AuthSessionDto? _currentSession;
    private bool _isValidating;
    private bool _suppressUnauthorized;

    public SessionController(
        IAuthClient authClient,
        BrowserAuthService browserAuth,
        HttpReceivingClient receivingClient,
        PersistedCookieHandler cookieHandler,
        SessionStore sessionStore,
        AppDataCache cache,
        AppNavigationState navState)
    {
        _authClient = authClient;
        _browserAuth = browserAuth;
        _receivingClient = receivingClient;
        _cookieHandler = cookieHandler;
        _sessionStore = sessionStore;
        _cache = cache;
        _navState = navState;

        // Synchronous load enables 0ms instant resume on startup.
        _currentSession = _sessionStore.LoadSession();
        _cookieHandler.OnUnauthorized = HandleUnauthorized;
    }

    public event Action? SessionChanged;

    public AuthSessionDto? CurrentSession
    {
        get { lock (_gate) return _currentSession; }
    }

    public bool IsAuthenticated => CurrentSession is not null;

    public bool MustChangePassword => CurrentSession?.MustChangePassword == true;

    public bool IsValidating
    {
        get { lock (_gate) return _isValidating; }
    }

    public async Task ValidateSessionAsync(CancellationToken ct = default)
    {
        if (CurrentSession is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_isValidating)
            {
                return;
            }
            _isValidating = true;
        }

        NotifyChanged();

        try
        {
            var fresh = await _authClient.GetCurrentSessionAsync(ct).ConfigureAwait(false);
            if (fresh is null)
            {
                ClearLocalSession();
                return;
            }

            lock (_gate)
            {
                _currentSession = fresh;
            }
            _sessionStore.SaveSession(fresh);
        }
        catch (InventoryRequestException)
        {
            // Keep cached session on non-401 API hiccups.
        }
        catch (HttpRequestException)
        {
            // Preserve cached session while offline or server restarting.
        }
        catch (OperationCanceledException)
        {
            // Preserve cached session on timeout/cancel.
        }
        catch (ObjectDisposedException)
        {
            // Preserve cached session if cancelled source was disposed.
        }
        finally
        {
            lock (_gate)
            {
                _isValidating = false;
            }
            NotifyChanged();
        }
    }

    public async Task<AuthSessionDto> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        lock (_gate) _suppressUnauthorized = true;
        try
        {
            var session = await _authClient.LoginAsync(new LoginRequest(username.Trim(), password), ct).ConfigureAwait(false);
            return ApplyAuthenticatedSession(session);
        }
        finally
        {
            lock (_gate) _suppressUnauthorized = false;
        }
    }

    public async Task<AuthSessionDto> LoginWithBrowserAsync(CancellationToken ct = default)
    {
        var exchangeRequest = await _browserAuth.AuthorizeAsync(ct).ConfigureAwait(false);
        lock (_gate) _suppressUnauthorized = true;
        try
        {
            var session = await _authClient.ExchangeMobileCodeAsync(exchangeRequest, ct).ConfigureAwait(false);
            return ApplyAuthenticatedSession(session);
        }
        finally
        {
            lock (_gate) _suppressUnauthorized = false;
        }
    }

    private AuthSessionDto ApplyAuthenticatedSession(AuthSessionDto session)
    {
        _receivingClient.ClearAntiforgeryToken();
        _cache.Clear();
        _navState.Clear();

        lock (_gate)
        {
            _currentSession = session;
        }

        _sessionStore.SaveSession(session);
        NotifyChanged();
        return session;
    }

    public async Task<AuthSessionDto> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var updated = await _authClient.ChangePasswordAsync(new ChangePasswordRequest(currentPassword, newPassword), ct).ConfigureAwait(false);
        _receivingClient.ClearAntiforgeryToken();

        lock (_gate)
        {
            _currentSession = updated;
        }

        _sessionStore.SaveSession(updated);
        NotifyChanged();
        return updated;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        lock (_gate) _suppressUnauthorized = true;
        try
        {
            await _authClient.LogoutAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Always clear local session even if server is unreachable.
        }
        finally
        {
            ClearLocalSession();
            lock (_gate) _suppressUnauthorized = false;
        }
    }

    private void HandleUnauthorized()
    {
        lock (_gate)
        {
            if (_suppressUnauthorized || _currentSession is null)
            {
                return;
            }
        }

        ClearLocalSession();
    }

    private void ClearLocalSession()
    {
        _cookieHandler.ClearCookies();
        _receivingClient.ClearAntiforgeryToken();
        _cache.Clear();
        _navState.Clear();
        _sessionStore.Clear();

        lock (_gate)
        {
            _currentSession = null;
            _isValidating = false;
        }

        NotifyChanged();
    }

    private void NotifyChanged() => SessionChanged?.Invoke();
}
