using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Security;

public sealed record DynamicPolicyRequirement(string PolicyName) : IAuthorizationRequirement;

public sealed class DynamicPolicyAuthorizationHandler(IServiceScopeFactory scopes, IHttpContextAccessor? httpContextAccessor = null)
    : AuthorizationHandler<DynamicPolicyRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        DynamicPolicyRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        // Resolve current membership for every HTTP request; cookie role claims
        // can outlive an administrator's role change or account deletion, while
        // memoizing within HttpContext.Items avoids repeating the same DB query
        // across dozens of policy checks in a single request.
        if (int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var httpContext = httpContextAccessor?.HttpContext;
            var cacheKey = $"__auth_roles_{userId}";
            if (httpContext is not null && httpContext.Items.TryGetValue(cacheKey, out var cached) && cached is string[] cachedRoles)
            {
                if (RolePermissionService.TryCheckCached(cachedRoles, requirement.PolicyName, out var granted))
                {
                    if (granted)
                    {
                        context.Succeed(requirement);
                    }
                    return;
                }

                await using var cachedScope = scopes.CreateAsyncScope();
                var cachedDb = cachedScope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (await RolePermissionService.HasPolicyForRolesAsync(cachedDb, cachedRoles, requirement.PolicyName, CancellationToken.None))
                {
                    context.Succeed(requirement);
                }
                return;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var userRoles = await db.UserRoles
                .Where(ur => ur.UserId == userId)
                .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name!)
                .Where(name => name != null)
                .ToArrayAsync(CancellationToken.None);

            if (httpContext is not null)
            {
                httpContext.Items[cacheKey] = userRoles;
            }

            if (userRoles.Length > 0 && await RolePermissionService.HasPolicyForRolesAsync(db, userRoles, requirement.PolicyName, CancellationToken.None))
            {
                context.Succeed(requirement);
            }
        }
    }
}

public static class RolePermissionService
{
    public static readonly (string PolicyName, string Title, string Description)[] ConfigurablePolicies =
    [
        (AppPolicies.ViewCostPrice, "View cost prices & margins", "Allow seeing item cost prices, stock valuation, and profit margins."),
        (AppPolicies.MakeSales, "Make sales & customer checkout", "Allow using the Point of Sale and billing customers."),
        (AppPolicies.ManageDrawer, "Open & count cash drawer", "Allow opening, counting, and closing location cash drawer shifts."),
        (AppPolicies.ManageInventory, "Manage items, stock & receiving", "Allow adding/editing items, receiving shipments, and managing inventory."),
        (AppPolicies.ManageStockAdjustment, "Stock adjustments & write-offs", "Allow recording direct stock adjustments and damaged/expired stock write-offs."),
        (AppPolicies.RecordExpense, "Record expenses & categories", "Allow viewing and recording store expenses and managing expense categories."),
        (AppPolicies.ManagePayroll, "Manage payroll & staff accounts", "Allow managing employees, monthly salaries, staff balances, and recording salary/bonus payments."),
        (AppPolicies.ManageParties, "Manage party balances & adjustments", "Allow creating customer/supplier accounts and adjusting balances or opening dues."),
        (AppPolicies.ApplyDiscount, "Apply sales discounts", "Allow applying line-item or invoice discounts during checkout."),
        (AppPolicies.ViewFinancialReports, "View financial reports", "Allow viewing profit & loss statements, financial summaries, cash/bank statements, and outstanding accounts."),
        (AppPolicies.ManageDebtAndBanking, "Manage debt & banking", "Allow viewing bank & digital accounts, fund transfers, lender balances, and recording borrowing and repayments."),
        (AppPolicies.ManagePaymentClearing, "Card & wallet payment clearing", "Allow viewing unsettled card and wallet clearing balances and recording provider payouts."),
        (AppPolicies.ManageCashTransfers, "Cash transfers & drawer adjustments", "Allow transferring cash between locations, recording manual drawer adjustments, and approving count variances.")
    ];

    public static readonly string[] ConfigurableRoles =
    [
        AppRoles.InventoryManager,
        AppRoles.SalesAssociate,
        AppRoles.InventoryViewer
    ];

    public static bool GetDefaultPermission(string roleName, string policyName) => (roleName, policyName) switch
    {
        (AppRoles.Admin, _) => true,
        (_, AppPolicies.ManageUsers) => false,
        (AppRoles.InventoryManager, AppPolicies.ManageInventory or AppPolicies.ManageDrawer or AppPolicies.MakeSales or AppPolicies.ViewCostPrice or AppPolicies.RecordExpense or AppPolicies.ManageParties or AppPolicies.ApplyDiscount or AppPolicies.ViewFinancialReports) => true,
        (AppRoles.SalesAssociate, AppPolicies.MakeSales or AppPolicies.ViewCostPrice or AppPolicies.ApplyDiscount) => true,
        (AppRoles.InventoryViewer, AppPolicies.ViewCostPrice or AppPolicies.ViewFinancialReports) => true,
        _ => false
    };

    public static string MapRoleOrPolicyToPolicy(string roleOrPolicy) => roleOrPolicy switch
    {
        AppRoles.Admin or AppPolicies.ManageUsers or AppPolicies.VoidSale => AppPolicies.ManageUsers,
        AppPolicies.ManageStockAdjustment => AppPolicies.ManageStockAdjustment,
        AppRoles.InventoryManager or AppPolicies.ManageInventory => AppPolicies.ManageInventory,
        AppPolicies.ManageDrawer => AppPolicies.ManageDrawer,
        AppRoles.SalesAssociate or AppPolicies.MakeSales => AppPolicies.MakeSales,
        AppRoles.InventoryViewer or AppPolicies.ViewCostPrice => AppPolicies.ViewCostPrice,
        AppPolicies.ManageDebtAndBanking => AppPolicies.ManageDebtAndBanking,
        "ManageDebt" => AppPolicies.ManageDebtAndBanking,
        AppPolicies.ManagePaymentClearing => AppPolicies.ManagePaymentClearing,
        AppPolicies.ManageCashTransfers => AppPolicies.ManageCashTransfers,
        _ => roleOrPolicy
    };

    public static async Task<bool> HasPolicyAsync(AppDbContext db, int userId, string roleOrPolicy, CancellationToken ct = default)
    {
        var userRoles = await db.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name!)
            .Where(name => name != null)
            .ToArrayAsync(ct);

        if (userRoles.Length == 0)
        {
            return false;
        }

        return await HasPolicyForRolesAsync(db, userRoles, roleOrPolicy, ct);
    }

    private static volatile IReadOnlyDictionary<(string RoleName, string PolicyName), bool>? _cachedOverrides;
    private static DateTimeOffset _cacheExpiresAt = DateTimeOffset.MinValue;
    private static readonly SemaphoreSlim _cacheLock = new(1, 1);

    public static void InvalidateCache()
    {
        _cachedOverrides = null;
        _cacheExpiresAt = DateTimeOffset.MinValue;
    }

    public static void SetCache(IReadOnlyDictionary<(string RoleName, string PolicyName), bool> overrides, TimeSpan? ttl = null)
    {
        _cachedOverrides = overrides;
        _cacheExpiresAt = DateTimeOffset.UtcNow.Add(ttl ?? TimeSpan.FromMinutes(5));
    }

    public static bool TryCheckCached(IReadOnlyCollection<string> roles, string roleOrPolicy, out bool granted)
    {
        if (roles.Contains(AppRoles.Admin))
        {
            granted = true;
            return true;
        }

        var policyName = MapRoleOrPolicyToPolicy(roleOrPolicy);
        if (policyName == AppPolicies.ManageUsers)
        {
            granted = false;
            return true;
        }

        var local = _cachedOverrides;
        if (local is not null && DateTimeOffset.UtcNow < _cacheExpiresAt)
        {
            foreach (var role in roles)
            {
                if (local.TryGetValue((role, policyName), out var isGranted))
                {
                    if (isGranted)
                    {
                        granted = true;
                        return true;
                    }
                }
                else if (GetDefaultPermission(role, policyName))
                {
                    granted = true;
                    return true;
                }
            }
            granted = false;
            return true;
        }

        granted = false;
        return false;
    }

    public static async Task<bool> HasPolicyForRolesAsync(
        AppDbContext db,
        IReadOnlyCollection<string> roles,
        string roleOrPolicy,
        CancellationToken ct = default)
    {
        if (roles.Contains(AppRoles.Admin))
        {
            return true;
        }

        var policyName = MapRoleOrPolicyToPolicy(roleOrPolicy);
        if (policyName == AppPolicies.ManageUsers)
        {
            return false;
        }

        var local = _cachedOverrides;
        if (local is null || DateTimeOffset.UtcNow >= _cacheExpiresAt)
        {
            await _cacheLock.WaitAsync(ct);
            try
            {
                if (_cachedOverrides is null || DateTimeOffset.UtcNow >= _cacheExpiresAt)
                {
                    _cachedOverrides = await db.RolePermissions.AsNoTracking()
                        .ToDictionaryAsync(rp => (rp.RoleName, rp.PolicyName), rp => rp.IsGranted, ct);
                    _cacheExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
                }
                local = _cachedOverrides;
            }
            finally
            {
                _cacheLock.Release();
            }
        }

        foreach (var role in roles)
        {
            if (local.TryGetValue((role, policyName), out var granted))
            {
                if (granted)
                {
                    return true;
                }
            }
            else if (GetDefaultPermission(role, policyName))
            {
                return true;
            }
        }

        return false;
    }

    public static async Task<IReadOnlyList<RolePermissionMatrixRow>> GetMatrixAsync(AppDbContext db, CancellationToken ct = default)
    {
        var saved = await db.RolePermissions.AsNoTracking()
            .ToDictionaryAsync(rp => (rp.RoleName, rp.PolicyName), rp => rp.IsGranted, ct);

        bool IsGranted(string role, string policy) =>
            saved.TryGetValue((role, policy), out var val) ? val : GetDefaultPermission(role, policy);

        return ConfigurablePolicies
            .Select(p => new RolePermissionMatrixRow(
                p.PolicyName,
                p.Title,
                p.Description,
                IsGranted(AppRoles.InventoryManager, p.PolicyName),
                IsGranted(AppRoles.SalesAssociate, p.PolicyName),
                IsGranted(AppRoles.InventoryViewer, p.PolicyName)))
            .ToArray();
    }

    public static async Task SaveMatrixAsync(
        AppDbContext db,
        int actorUserId,
        IReadOnlySet<(string RoleName, string PolicyName)> grantedSet,
        CancellationToken ct = default)
    {
        var existing = await db.RolePermissions.ToListAsync(ct);
        var byKey = existing.ToDictionary(rp => (rp.RoleName, rp.PolicyName));
        var now = DateTimeOffset.UtcNow;

        foreach (var role in ConfigurableRoles)
        {
            foreach (var (policy, _, _) in ConfigurablePolicies)
            {
                var isGranted = grantedSet.Contains((role, policy));
                if (byKey.TryGetValue((role, policy), out var row))
                {
                    if (row.IsGranted != isGranted)
                    {
                        row.IsGranted = isGranted;
                        row.UpdatedAt = now;
                        row.UpdatedByUserId = actorUserId;
                    }
                }
                else
                {
                    db.RolePermissions.Add(new RolePermission
                    {
                        RoleName = role,
                        PolicyName = policy,
                        IsGranted = isGranted,
                        CreatedAt = now,
                        CreatedByUserId = actorUserId
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
        InvalidateCache();
    }
}
