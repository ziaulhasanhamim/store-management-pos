using POSApp.Shared.Security;

namespace POSApp.Shared.DTOs;

public sealed record LoginRequest(string Username, string Password);

public sealed record MobileAuthExchangeRequest(string Code, string CodeVerifier, string RedirectUri);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record AuthSessionDto(
    int UserId,
    string Username,
    string[] Roles,
    string[] Permissions,
    bool MustChangePassword,
    int? CashLocationId,
    string StoreName,
    string CurrencyCode,
    bool SupportsServicing,
    DateTimeOffset ServerTimeUtc)
{
    public bool HasPermission(string policy) =>
        Roles.Contains(AppRoles.Admin, StringComparer.OrdinalIgnoreCase)
        || Permissions.Contains(policy, StringComparer.OrdinalIgnoreCase);
}
