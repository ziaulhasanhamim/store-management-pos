using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpAuthClient(HttpClient http) : IAuthClient
{
    public async Task<AuthSessionDto> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/login", request, ct);
        return await ReadRequiredAsync<AuthSessionDto>(response, ct);
    }

    public async Task<AuthSessionDto?> GetCurrentSessionAsync(CancellationToken ct = default)
    {
        using var response = await http.GetAsync("api/auth/me", ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }
        return await ReadRequiredAsync<AuthSessionDto>(response, ct);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/auth/logout", content: null, ct);
        if (!response.IsSuccessStatusCode)
        {
            await ThrowForFailureAsync(response, ct);
        }
    }

    public async Task<AuthSessionDto> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/change-password", request, ct);
        return await ReadRequiredAsync<AuthSessionDto>(response, ct);
    }

    private static async Task<T> ReadRequiredAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            await ThrowForFailureAsync(response, ct);
        }

        var result = await response.Content.ReadFromJsonAsync<T>(ct);
        return result ?? throw new InventoryRequestException("The server returned an empty response.");
    }

    private static async Task ThrowForFailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Invalid username or password.",
            HttpStatusCode.Locked => "Account is temporarily locked. Try again later.",
            HttpStatusCode.Forbidden => "Your account no longer has access to this operation.",
            _ => "The request failed. Please try again."
        };

        try
        {
            var error = await response.Content.ReadFromJsonAsync<InventoryApiError>(ct);
            if (!string.IsNullOrWhiteSpace(error?.Message))
            {
                message = error.Message;
            }
        }
        catch (JsonException)
        {
            // Keep the status-based message if the response is not JSON.
        }

        throw new InventoryRequestException(message);
    }
}
