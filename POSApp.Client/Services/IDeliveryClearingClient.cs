using POSApp.Client.DTOs;

namespace POSApp.Client.Services;

public interface IDeliveryClearingClient
{
    Task<DeliveryClearingPageData> ReadAsync(int? locationId = null, CancellationToken ct = default);
    Task<int> MarkDeliveredAsync(MarkDeliveredInput input, CancellationToken ct = default);
    Task<int> ReturnDeliveryAsync(ReturnDeliveryInput input, CancellationToken ct = default);
    Task<int> RecordCodPayoutAsync(RecordPayoutInput input, CancellationToken ct = default);
    Task<DeliveryMarginReportDto> GetDeliveryMarginReportAsync(DateOnly? startDate = null, DateOnly? endDate = null, int? locationId = null, string? courier = null, CancellationToken ct = default);
}
