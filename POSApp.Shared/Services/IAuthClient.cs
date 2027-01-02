using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IAuthClient
{
    Task<AuthSessionDto> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AuthSessionDto> ExchangeMobileCodeAsync(MobileAuthExchangeRequest request, CancellationToken ct = default);
    Task<AuthSessionDto?> GetCurrentSessionAsync(CancellationToken ct = default);
    Task LogoutAsync(CancellationToken ct = default);
    Task<AuthSessionDto> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);
}
