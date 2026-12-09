using Microsoft.AspNetCore.Antiforgery;
using POSApp.Client.DTOs;
using POSApp.Services;

namespace POSApp.Endpoints;

public static class DeliveryClearingEndpoints
{
    public static RouteGroupBuilder MapDeliveryClearingEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization(AppPolicies.ManagePaymentClearing);
        group.AddEndpointFilter<StoreRequestFilter>();
        group.AddEndpointFilter(async (ctx, next) =>
        {
            var settings = await ctx.HttpContext.RequestServices.GetRequiredService<AppSettingsService>()
                .GetAsync(ctx.HttpContext.RequestAborted);
            if (!settings.OnlineDeliveryEnabled)
            {
                return Results.NotFound(new { error = "Online delivery and COD is currently disabled in app settings." });
            }
            return await next(ctx);
        });
        group.MapGet("/antiforgery", GetToken);
        group.MapGet("/", GetPageDataAsync);
        group.MapPost("/deliver", MarkDeliveredAsync);
        group.MapPost("/return", ReturnDeliveryAsync);
        group.MapPost("/payout", RecordCodPayoutAsync);
        group.MapGet("/margin", GetDeliveryMarginReportAsync);
        return group;
    }

    public static AntiforgeryResponse GetToken(HttpContext context, IAntiforgery antiforgery)
    {
        context.Response.Headers.CacheControl = "no-store";
        return new(antiforgery.GetAndStoreTokens(context).RequestToken!);
    }

    public static Task<DeliveryClearingPageData> GetPageDataAsync(
        int? locationId, HttpContext context, DeliveryClearingService delivery)
    {
        return delivery.GetPageDataAsync(context.User, locationId, context.RequestAborted);
    }

    public static Task<int> MarkDeliveredAsync(
        MarkDeliveredInput input, HttpContext context, DeliveryClearingService delivery)
    {
        return delivery.MarkDeliveredAsync(context.User, input, context.RequestAborted);
    }

    public static Task<int> ReturnDeliveryAsync(
        ReturnDeliveryInput input, HttpContext context, DeliveryClearingService delivery)
    {
        return delivery.ReturnDeliveryAsync(context.User, input, context.RequestAborted);
    }

    public static Task<int> RecordCodPayoutAsync(
        RecordPayoutInput input, HttpContext context, DeliveryClearingService delivery)
    {
        return delivery.RecordCodPayoutAsync(context.User, input, context.RequestAborted);
    }

    public static Task<DeliveryMarginReportDto> GetDeliveryMarginReportAsync(
        DateOnly? startDate, DateOnly? endDate, int? locationId, string? courier, HttpContext context, DeliveryClearingService delivery)
    {
        return delivery.GetDeliveryMarginReportAsync(context.User, startDate, endDate, locationId, courier, context.RequestAborted);
    }
}
