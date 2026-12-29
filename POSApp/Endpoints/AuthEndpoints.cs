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
