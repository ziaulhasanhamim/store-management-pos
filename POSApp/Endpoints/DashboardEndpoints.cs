using POSApp.Services;

namespace POSApp.Endpoints;

public static class DashboardEndpoints
{
    public static RouteGroupBuilder MapDashboardEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization();
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("", GetDashboardAsync);
        group.MapGet("/pace", GetMonthPaceAsync);
        return group;
    }

    public static Task<DashboardData> GetDashboardAsync(HttpContext context, InventoryService inventory) =>
        inventory.DashboardAsync(context.User, context.RequestAborted, includeForecast: false);

    public static Task<DashboardMonthPaceResult> GetMonthPaceAsync(HttpContext context, InventoryService inventory) =>
        inventory.LoadDashboardMonthPaceAsync(context.User, context.RequestAborted);
}
