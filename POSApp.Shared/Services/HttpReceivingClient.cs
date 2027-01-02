using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpReceivingClient(HttpClient http) : IReceivingClient
{
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _cachedToken;

    public void ClearAntiforgeryToken() => _cachedToken = null;

    private async Task<string> GetAntiforgeryTokenAsync(string tokenPath, CancellationToken cancellationToken = default)
    {
        var token = _cachedToken;
        if (!string.IsNullOrEmpty(token))
        {
            return token;
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            token = _cachedToken;
            if (!string.IsNullOrEmpty(token))
            {
                return token;
            }

            var responseToken = await ReadAsync<AntiforgeryResponse>(tokenPath, cancellationToken).ConfigureAwait(false);
            _cachedToken = responseToken.Token;
            return responseToken.Token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }
    public Task<IReadOnlyList<ItemRow>> SearchAsync(string search, CancellationToken cancellationToken = default, int? locationId = null, bool receivableOnly = false)
    {
        var path = $"api/inventory/items?search={Uri.EscapeDataString(search)}";
        if (locationId is not null)
        {
            path += $"&locationId={locationId}";
        }
        if (receivableOnly)
        {
            path += "&receivableOnly=true";
        }
        return ReadAsync<IReadOnlyList<ItemRow>>(path, cancellationToken);
    }

    public Task<TransferResult> TransferAsync(TransferCommand command)
    {
        return WriteAsync<TransferCommand, TransferResult>("api/inventory/transfers", command);
    }

    public Task<ReceivingOptions> OptionsAsync()
    {
        return ReadAsync<ReceivingOptions>("api/inventory/options");
    }

    public Task<ItemRow> SaveProductAsync(ProductInput input)
    {
        return WriteAsync<ProductInput, ItemRow>("api/inventory/items", input);
    }

    public Task<int> AddSupplierAsync(SupplierInput input)
    {
        return WriteAsync<SupplierInput, int>("api/inventory/suppliers", input);
    }

    public Task<int> AddLocationAsync(LocationInput input)
    {
        return WriteAsync<LocationInput, int>("api/inventory/locations", input);
    }

    public Task<ReceiveResult> ReceiveAsync(ReceiveCommand command)
    {
        return WriteAsync<ReceiveCommand, ReceiveResult>("api/inventory/receipts", command);
    }

    public Task<IReadOnlyList<ReceiptRow>> ReceiptsAsync(CancellationToken ct = default)
    {
        return ReadAsync<IReadOnlyList<ReceiptRow>>("api/inventory/receipts", ct);
    }

    public Task<PurchaseDetail?> GetReceiptAsync(int id, CancellationToken ct = default)
    {
        return ReadOrNotFoundAsync<PurchaseDetail>($"api/inventory/receipts/{id}", ct);
    }

    public Task<PagedResult<TransferRow>> TransferHistoryAsync(int page = 1, int pageSize = 30, CancellationToken ct = default)
    {
        return ReadAsync<PagedResult<TransferRow>>($"api/inventory/transfers/history?page={page}&pageSize={pageSize}", ct);
    }

    public async Task<(byte[] Bytes, string FileName)> ReadBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        using var response = await GetSafeAsync(path, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Your session expired. Sign in again.",
                HttpStatusCode.Forbidden => "Your account no longer has access to this operation.",
                _ => "The request failed. Please try again."
            };
            try
            {
                var error = await response.Content.ReadFromJsonAsync<InventoryApiError>(cancellationToken);
                message = error?.Message ?? message;
            }
            catch (JsonException)
            {
                // Keep the status-based message if a proxy returned a non-JSON response.
            }
            throw new InventoryRequestException(message);
        }

        var disposition = response.Content.Headers.ContentDisposition;
        var rawFileName = disposition?.FileNameStar ?? disposition?.FileName;
        var fileName = !string.IsNullOrWhiteSpace(rawFileName)
            ? rawFileName.Trim().Trim('"')
            : Path.GetFileName(path.Split('?', 2)[0]);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "export.bin";
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return (bytes, fileName);
    }

    public async Task<T> ReadAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        using var response = await GetSafeAsync(path, cancellationToken);
        return await ReadResponseAsync<T>(response, cancellationToken);
    }

    public async Task<T?> ReadOptionalAsync<T>(string path, CancellationToken cancellationToken = default) where T : class
    {
        using var response = await GetSafeAsync(path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        return await ReadResponseAsync<T?>(response, cancellationToken, allowEmpty: true);
    }

    public async Task<T?> ReadOrNotFoundAsync<T>(string path, CancellationToken cancellationToken = default) where T : class
    {
        using var response = await GetSafeAsync(path, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        return await ReadResponseAsync<T?>(response, cancellationToken, allowEmpty: true);
    }

    public async Task<TResult> WriteAsync<TInput, TResult>(string path, TInput input, string tokenPath = "api/inventory/antiforgery", CancellationToken cancellationToken = default)
    {
        // The same-origin browser sends the Identity and antiforgery cookies automatically.
        var token = await GetAntiforgeryTokenAsync(tokenPath, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Content = JsonContent.Create(input);
        request.Headers.Add("X-CSRF-TOKEN", token);

        using var response = await SendSafeAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _cachedToken = null;
        }
        return await ReadResponseAsync<TResult>(response, cancellationToken);
    }

    public async Task<TResult> PutAsync<TInput, TResult>(string path, TInput input, string tokenPath = "api/inventory/antiforgery")
    {
        var token = await GetAntiforgeryTokenAsync(tokenPath);

        using var request = new HttpRequestMessage(HttpMethod.Put, path);
        request.Content = JsonContent.Create(input);
        request.Headers.Add("X-CSRF-TOKEN", token);

        using var response = await SendSafeAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            _cachedToken = null;
        }
        return await ReadResponseAsync<TResult>(response);
    }

    public async Task WriteNoContentAsync<TInput>(string path, TInput input, HttpMethod? method = null, string tokenPath = "api/inventory/antiforgery")
    {
        var token = await GetAntiforgeryTokenAsync(tokenPath);

        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        request.Content = JsonContent.Create(input);
        request.Headers.Add("X-CSRF-TOKEN", token);

        using var response = await SendSafeAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            _cachedToken = null;
            await ReadResponseAsync<object>(response, allowEmpty: true);
        }
    }

    public async Task DeleteAsync(string path, string tokenPath = "api/inventory/antiforgery")
    {
        var token = await GetAntiforgeryTokenAsync(tokenPath);

        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        request.Headers.Add("X-CSRF-TOKEN", token);
        using var response = await SendSafeAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            _cachedToken = null;
            await ReadResponseAsync<object>(response, allowEmpty: true);
        }
    }

    public async Task<TResult> DeleteAsync<TResult>(string path, string tokenPath = "api/inventory/antiforgery", CancellationToken cancellationToken = default)
    {
        var token = await GetAntiforgeryTokenAsync(tokenPath, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        request.Headers.Add("X-CSRF-TOKEN", token);
        using var response = await SendSafeAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _cachedToken = null;
        }
        return await ReadResponseAsync<TResult>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> GetSafeAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetAsync(path, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InventoryRequestException("The request timed out. Please try again.");
        }
    }

    private async Task<HttpResponseMessage> SendSafeAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InventoryRequestException("The request timed out. Please try again.");
        }
    }

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken = default, bool allowEmpty = false)
    {
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Your session expired. Sign in again.",
                HttpStatusCode.Forbidden => "Your account no longer has access to this operation.",
                _ => "The request failed. Please try again."
            };

            try
            {
                var error = await response.Content.ReadFromJsonAsync<InventoryApiError>(cancellationToken);
                message = error?.Message ?? message;
            }
            catch (JsonException)
            {
                // Keep the status-based message if a proxy returned a non-JSON response.
            }

            throw new InventoryRequestException(message);
        }

        var result = await response.Content.ReadFromJsonAsync<T>(cancellationToken);
        if (result is null && !allowEmpty)
        {
            throw new InventoryRequestException("The server returned an empty response.");
        }
        return result!;
    }

}
