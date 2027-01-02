using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;
using POSApp.Services;
using POSApp.Shared.DTOs;

namespace POSApp.Endpoints;

public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/login", LoginAsync).AllowAnonymous().DisableAntiforgery();
        group.MapPost("/mobile-exchange", MobileExchangeAsync).AllowAnonymous().DisableAntiforgery();
        group.MapGet("/me", MeAsync).RequireAuthorization();
        group.MapPost("/logout", LogoutAsync).RequireAuthorization().DisableAntiforgery();
        group.MapPost("/change-password", ChangePasswordAsync).RequireAuthorization().DisableAntiforgery();
        group.MapGet("/antiforgery", InventoryEndpoints.GetAntiforgeryToken).RequireAuthorization();
        return group;
    }

    public static async Task<IResult> LoginAsync(
        LoginRequest request,
        SignInManager<User> signInManager,
        UserManager<User> userManager,
        AppDbContext db,
        IConfiguration config,
        CancellationToken ct)
    {
        var username = request.Username?.Trim() ?? "";
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(request.Password))
        {
            return Results.BadRequest(new InventoryApiError("Enter both username and password."));
        }

        var result = await signInManager.PasswordSignInAsync(username, request.Password, isPersistent: true, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            return Results.Json(
                new InventoryApiError("Account is temporarily locked due to too many failed attempts. Please try again later."),
                statusCode: StatusCodes.Status423Locked);
        }

        if (!result.Succeeded)
        {
            return Results.Json(
                new InventoryApiError("Invalid username or password."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var user = await userManager.FindByNameAsync(username);
        if (user is null)
        {
            return Results.Json(
                new InventoryApiError("Invalid username or password."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Ok(await BuildSessionAsync(user, userManager, db, config, ct));
    }

    public static async Task<IResult> MobileLoginAsync(
        HttpContext context,
        UserManager<User> userManager,
        MobileAuthCodeStore codeStore)
    {
        context.Response.Headers.CacheControl = "no-store";

        var redirectUri = context.Request.Query["redirect_uri"].ToString();
        var codeChallenge = context.Request.Query["code_challenge"].ToString();
        var codeChallengeMethod = context.Request.Query["code_challenge_method"].ToString();
        var state = context.Request.Query["state"].ToString();

        if (!MobileAuthCodeStore.IsAllowedRedirectUri(redirectUri))
        {
            return Results.Content(
                BuildMobileLoginErrorHtml("Invalid redirect URI. Please restart sign-in from the RetailPOS app."),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!string.Equals(codeChallengeMethod, "S256", StringComparison.Ordinal))
        {
            return Results.Content(
                BuildMobileLoginErrorHtml("Unsupported PKCE challenge method. S256 is required."),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!MobileAuthCodeStore.IsValidCodeChallenge(codeChallenge))
        {
            return Results.Content(
                BuildMobileLoginErrorHtml("Invalid PKCE code challenge. Please restart sign-in from the RetailPOS app."),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            return Results.Challenge();
        }

        var code = codeStore.Issue(user.Id, redirectUri, codeChallenge);
        var callbackUrl = string.IsNullOrEmpty(state)
            ? $"{redirectUri}?code={Uri.EscapeDataString(code)}"
            : $"{redirectUri}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}";

        if (redirectUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Redirect(callbackUrl);
        }

        return Results.Content(
            BuildCustomSchemeRedirectHtml(callbackUrl),
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status200OK);
    }

    public static async Task<IResult> MobileExchangeAsync(
        MobileAuthExchangeRequest request,
        HttpContext context,
        MobileAuthCodeStore codeStore,
        UserManager<User> userManager,
        SignInManager<User> signInManager,
        AppDbContext db,
        IConfiguration config,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (request is null
            || !codeStore.TryConsume(request.Code, request.RedirectUri, request.CodeVerifier, out var userId))
        {
            return Results.Json(
                new InventoryApiError("Invalid or expired sign-in code. Please try signing in again."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var user = await userManager.FindByIdAsync(userId.ToString(CultureInfo.InvariantCulture));
        if (user is null)
        {
            return Results.Json(
                new InventoryApiError("Invalid or expired sign-in code. Please try signing in again."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            return Results.Json(
                new InventoryApiError("Account is temporarily locked due to too many failed attempts. Please try again later."),
                statusCode: StatusCodes.Status423Locked);
        }

        await signInManager.SignInAsync(user, isPersistent: true);
        return Results.Ok(await BuildSessionAsync(user, userManager, db, config, ct));
    }

    private static string BuildCustomSchemeRedirectHtml(string callbackUrl)
    {
        var htmlUrl = WebUtility.HtmlEncode(callbackUrl);
        var jsUrl = JavaScriptEncoder.Default.Encode(callbackUrl);
        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <meta http-equiv="refresh" content="0;url={{htmlUrl}}" />
              <title>Returning to RetailPOS</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #f4f6fa; color: #0f172a; display: flex; align-items: center; justify-content: center; min-height: 100vh; margin: 0; padding: 20px; }
                .card { background: #ffffff; border: 1px solid #e2e8f0; border-radius: 16px; padding: 32px; max-width: 420px; width: 100%; text-align: center; box-shadow: 0 10px 25px rgba(15, 23, 42, 0.06); }
                h1 { font-size: 20px; margin: 0 0 8px; }
                p { font-size: 14px; color: #475569; margin: 0 0 24px; line-height: 1.5; }
                a.btn { display: inline-block; background: #2563eb; color: #ffffff; text-decoration: none; font-weight: 600; font-size: 14px; padding: 12px 24px; border-radius: 10px; }
                a.btn:hover { background: #1d4ed8; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>Signed in</h1>
                <p>Returning you to the RetailPOS app. If it does not open automatically, tap the button below.</p>
                <a class="btn" href="{{htmlUrl}}">Open RetailPOS</a>
              </div>
              <script>window.location.replace("{{jsUrl}}");</script>
            </body>
            </html>
            """;
    }

    private static string BuildMobileLoginErrorHtml(string message)
    {
        var encoded = WebUtility.HtmlEncode(message);
        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Sign-in Error · RetailPOS</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #f4f6fa; color: #0f172a; display: flex; align-items: center; justify-content: center; min-height: 100vh; margin: 0; padding: 20px; }
                .card { background: #ffffff; border: 1px solid #fecaca; border-radius: 16px; padding: 32px; max-width: 420px; width: 100%; text-align: center; box-shadow: 0 10px 25px rgba(15, 23, 42, 0.06); }
                h1 { font-size: 20px; color: #b91c1c; margin: 0 0 8px; }
                p { font-size: 14px; color: #475569; margin: 0; line-height: 1.5; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>Could not complete sign-in</h1>
                <p>{{encoded}}</p>
              </div>
            </body>
            </html>
            """;
    }

    public static async Task<IResult> MeAsync(
        HttpContext context,
        UserManager<User> userManager,
        AppDbContext db,
        IConfiguration config,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            return Results.Json(
                new InventoryApiError("Your session expired. Sign in again."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Ok(await BuildSessionAsync(user, userManager, db, config, ct));
    }

    public static async Task<IResult> LogoutAsync(SignInManager<User> signInManager)
    {
        await signInManager.SignOutAsync();
        return Results.NoContent();
    }

    public static async Task<IResult> ChangePasswordAsync(
        ChangePasswordRequest request,
        HttpContext context,
        UserAdministration administration,
        UserManager<User> userManager,
        SignInManager<User> signInManager,
        PasswordChangeTracker passwordTracker,
        AppDbContext db,
        IConfiguration config,
        CancellationToken ct)
    {
        var result = await administration.ChangeOwnPasswordAsync(
            context.User,
            request.CurrentPassword,
            request.NewPassword,
            request.NewPassword);

        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(error => error.Description));
            return Results.BadRequest(new InventoryApiError(string.IsNullOrWhiteSpace(message) ? "Could not change password." : message));
        }

        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            return Results.Json(
                new InventoryApiError("Account not found."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        passwordTracker.Set(user.Id, false);
        await signInManager.RefreshSignInAsync(user);

        return Results.Ok(await BuildSessionAsync(user, userManager, db, config, ct));
    }

    private static async Task<AuthSessionDto> BuildSessionAsync(
        User user,
        UserManager<User> userManager,
        AppDbContext db,
        IConfiguration config,
        CancellationToken ct)
    {
        var roles = (await userManager.GetRolesAsync(user)).ToArray();
        var permissions = new List<string>();
        foreach (var (policyName, _, _) in RolePermissionService.ConfigurablePolicies)
        {
            if (await RolePermissionService.HasPolicyForRolesAsync(db, roles, policyName, ct))
            {
                permissions.Add(policyName);
            }
        }

        if (roles.Contains(AppRoles.Admin, StringComparer.OrdinalIgnoreCase))
        {
            permissions.Add(AppPolicies.ManageUsers);
            permissions.Add(AppPolicies.VoidSale);
        }

        return new AuthSessionDto(
            user.Id,
            user.UserName ?? "",
            roles,
            permissions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            user.MustChangePassword,
            user.CashLocationId,
            config["StoreName"] ?? "RetailPOS",
            config["CurrencyCode"] ?? "BDT",
            SupportsServicing: false,
            DateTimeOffset.UtcNow);
    }
}
