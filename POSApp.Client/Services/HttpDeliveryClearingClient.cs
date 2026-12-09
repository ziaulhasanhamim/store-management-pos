using POSApp.Client.DTOs;

namespace POSApp.Client.Services;

public sealed class HttpDeliveryClearingClient(HttpReceivingClient http) : IDeliveryClearingClient
{
    public Task<DeliveryClearingPageData> ReadAsync(int? locationId = null, CancellationToken ct = default)
    {
        var path = "api/delivery/clearing";
        if (locationId.HasValue && locationId.Value > 0)
        {
            path += $"?locationId={locationId.Value}";
        }
        return http.ReadAsync<DeliveryClearingPageData>(path, ct);
    }

    public Task<int> MarkDeliveredAsync(MarkDeliveredInput input, CancellationToken ct = default)
    {
        return http.WriteAsync<MarkDeliveredInput, int>("api/delivery/clearing/deliver", input, "api/delivery/clearing/antiforgery");
    }

    public Task<int> ReturnDeliveryAsync(ReturnDeliveryInput input, CancellationToken ct = default)
    {
        return http.WriteAsync<ReturnDeliveryInput, int>("api/delivery/clearing/return", input, "api/delivery/clearing/antiforgery");
    }

    public Task<int> RecordCodPayoutAsync(RecordPayoutInput input, CancellationToken ct = default)
    {
        return http.WriteAsync<RecordPayoutInput, int>("api/delivery/clearing/payout", input, "api/delivery/clearing/antiforgery");
    }

    public Task<DeliveryMarginReportDto> GetDeliveryMarginReportAsync(DateOnly? startDate = null, DateOnly? endDate = null, int? locationId = null, string? courier = null, CancellationToken ct = default)
    {
        var queryParams = new List<string>();
        if (startDate.HasValue) queryParams.Add($"startDate={startDate.Value:yyyy-MM-dd}");
        if (endDate.HasValue) queryParams.Add($"endDate={endDate.Value:yyyy-MM-dd}");
        if (locationId.HasValue && locationId.Value > 0) queryParams.Add($"locationId={locationId.Value}");
        if (!string.IsNullOrWhiteSpace(courier)) queryParams.Add($"courier={Uri.EscapeDataString(courier.Trim())}");
        var path = "api/delivery/clearing/margin" + (queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "");
        return http.ReadAsync<DeliveryMarginReportDto>(path, ct);
    }
}
