using Microsoft.AspNetCore.Components.Authorization;
using POSApp.Client.DTOs;
using POSApp.Client.Services;

namespace POSApp.Services;

public sealed class ServerDeliveryClearingClient : IDeliveryClearingClient, IDisposable
{
    private readonly DeliveryClearingService delivery;
    private readonly AuthenticationStateProvider authentication;
    private Task<AuthenticationState>? state;

    public ServerDeliveryClearingClient(DeliveryClearingService delivery, AuthenticationStateProvider authentication)
    {
        this.delivery = delivery;
        this.authentication = authentication;
        authentication.AuthenticationStateChanged += StateChanged;
    }

    private void StateChanged(Task<AuthenticationState> current)
    {
        state = current;
    }

    private Task<AuthenticationState> StateAsync() => state ?? authentication.GetAuthenticationStateAsync();

    public async Task<DeliveryClearingPageData> ReadAsync(int? locationId = null, CancellationToken ct = default)
    {
        var user = (await StateAsync()).User;
        return await delivery.GetPageDataAsync(user, locationId, ct);
    }

    public async Task<int> MarkDeliveredAsync(MarkDeliveredInput input, CancellationToken ct = default)
    {
        var user = (await StateAsync()).User;
        return await delivery.MarkDeliveredAsync(user, input, ct);
    }

    public async Task<int> ReturnDeliveryAsync(ReturnDeliveryInput input, CancellationToken ct = default)
    {
        var user = (await StateAsync()).User;
        return await delivery.ReturnDeliveryAsync(user, input, ct);
    }

    public async Task<int> RecordCodPayoutAsync(RecordPayoutInput input, CancellationToken ct = default)
    {
        var user = (await StateAsync()).User;
        return await delivery.RecordCodPayoutAsync(user, input, ct);
    }

    public async Task<DeliveryMarginReportDto> GetDeliveryMarginReportAsync(DateOnly? startDate = null, DateOnly? endDate = null, int? locationId = null, string? courier = null, CancellationToken ct = default)
    {
        var user = (await StateAsync()).User;
        return await delivery.GetDeliveryMarginReportAsync(user, startDate, endDate, locationId, courier, ct);
    }

    public void Dispose()
    {
        authentication.AuthenticationStateChanged -= StateChanged;
    }
}
