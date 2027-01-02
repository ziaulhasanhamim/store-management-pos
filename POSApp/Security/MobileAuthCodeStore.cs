using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace POSApp.Security;

/// <summary>
/// In-memory single-use authorization code store for RFC 8252 system-browser login with PKCE (S256).
/// Codes are keyed by SHA-256 hash so raw authorization codes are never retained in memory.
/// </summary>
public sealed class MobileAuthCodeStore
{
    public const string CustomSchemeRedirectUri = "retailpos://auth/callback";
    public const string CallbackPath = "/auth/callback";
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(90);

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public MobileAuthCodeStore()
        : this(TimeProvider.System, DefaultTtl)
    {
    }

    internal MobileAuthCodeStore(TimeProvider timeProvider, TimeSpan ttl)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _ttl = ttl > TimeSpan.Zero ? ttl : throw new ArgumentOutOfRangeException(nameof(ttl));
    }

    private sealed record Entry(int UserId, string RedirectUri, string CodeChallenge, DateTimeOffset ExpiresAtUtc);

    public string Issue(int userId, string redirectUri, string codeChallenge)
    {
        if (!IsAllowedRedirectUri(redirectUri))
        {
            throw new ArgumentException("Redirect URI is not allowed.", nameof(redirectUri));
        }

        if (!IsValidCodeChallenge(codeChallenge))
        {
            throw new ArgumentException("Code challenge is invalid.", nameof(codeChallenge));
        }

        var now = _timeProvider.GetUtcNow();
        PruneExpired(now);

        var code = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var key = HashCodeKey(code);
        var entry = new Entry(userId, redirectUri, codeChallenge, now + _ttl);

        if (!_entries.TryAdd(key, entry))
        {
            throw new InvalidOperationException("Failed to store authorization code.");
        }

        return code;
    }

    public bool TryConsume(string? code, string? redirectUri, string? codeVerifier, out int userId)
    {
        userId = 0;

        var now = _timeProvider.GetUtcNow();
        PruneExpired(now);

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(redirectUri) || string.IsNullOrWhiteSpace(codeVerifier))
        {
            return false;
        }

        if (!IsAllowedRedirectUri(redirectUri))
        {
            return false;
        }

        var key = HashCodeKey(code);
        if (!_entries.TryRemove(key, out var entry))
        {
            return false;
        }

        if (now > entry.ExpiresAtUtc)
        {
            return false;
        }

        if (!string.Equals(entry.RedirectUri, redirectUri, StringComparison.Ordinal))
        {
            return false;
        }

        var expectedChallenge = ComputeCodeChallenge(codeVerifier);
        var actualBytes = Encoding.ASCII.GetBytes(entry.CodeChallenge);
        var expectedBytes = Encoding.ASCII.GetBytes(expectedChallenge);
        if (!CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
        {
            return false;
        }

        userId = entry.UserId;
        return true;
    }

    public static bool IsAllowedRedirectUri(string? redirectUri)
    {
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            return false;
        }

        // Reject control characters, whitespace, queries, fragments, or user info upfront.
        if (redirectUri.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            || redirectUri.Contains('#')
            || redirectUri.Contains('?'))
        {
            return false;
        }

        if (string.Equals(redirectUri, CustomSchemeRedirectUri, StringComparison.Ordinal))
        {
            return true;
        }

        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var isLoopbackHost = string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        if (!isLoopbackHost)
        {
            return false;
        }

        if (uri.Port is < 1 or > 65535)
        {
            return false;
        }

        // Require an explicit port segment (http://127.0.0.1:<port>/auth/callback).
        // Check the raw URI string because Uri.Authority strips the default port (:80).
        var authorityStart = uri.Scheme.Length + 3;
        var pathStart = redirectUri.IndexOf('/', authorityStart);
        var rawAuthority = pathStart >= 0 ? redirectUri[authorityStart..pathStart] : redirectUri[authorityStart..];
        if (!rawAuthority.Contains(':'))
        {
            return false;
        }

        return string.Equals(uri.AbsolutePath, CallbackPath, StringComparison.Ordinal);
    }

    public static bool IsValidCodeChallenge(string? codeChallenge)
    {
        if (string.IsNullOrWhiteSpace(codeChallenge) || codeChallenge.Length is < 43 or > 128)
        {
            return false;
        }

        foreach (var ch in codeChallenge)
        {
            var valid = (ch is >= 'A' and <= 'Z')
                || (ch is >= 'a' and <= 'z')
                || (ch is >= '0' and <= '9')
                || ch is '-' or '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    public static string ComputeCodeChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string HashCodeKey(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    private void PruneExpired(DateTimeOffset now)
    {
        foreach (var pair in _entries)
        {
            if (now > pair.Value.ExpiresAtUtc)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }
    }
}
