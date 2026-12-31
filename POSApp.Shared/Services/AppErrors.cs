using System.Net;
using ErrorOr;

namespace POSApp.Shared.Services;

/// <summary>
/// Centralized <see cref="ErrorOr{T}"/> error constructors and exception-to-result helpers.
/// Replaces deeply nested try/catch blocks across HTTP clients and MAUI views with explicit,
/// AOT-safe typed results.
/// </summary>
public static class AppErrors
{
    public const int CanceledType = 100;
    public const int NetworkType = 101;

    public static Error Canceled(string description = "Request was canceled.") =>
        Error.Custom(CanceledType, "Request.Canceled", description);

    public static Error Network(string description = "Network error. Check your connection and try again.") =>
        Error.Custom(NetworkType, "Request.Network", description);

    public static Error FromStatusCode(HttpStatusCode statusCode, string? message = null)
    {
        var text = string.IsNullOrWhiteSpace(message)
            ? DefaultMessageForStatus(statusCode)
            : message.Trim();

        return statusCode switch
        {
            HttpStatusCode.BadRequest => Error.Validation($"Http.{(int)statusCode}", text),
            HttpStatusCode.Unauthorized => Error.Unauthorized($"Http.{(int)statusCode}", text),
            HttpStatusCode.Forbidden => Error.Forbidden($"Http.{(int)statusCode}", text),
            HttpStatusCode.NotFound => Error.NotFound($"Http.{(int)statusCode}", text),
            HttpStatusCode.Conflict => Error.Conflict($"Http.{(int)statusCode}", text),
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => Network(text),
            HttpStatusCode.UnprocessableEntity => Error.Validation($"Http.{(int)statusCode}", text),
            _ => Error.Failure($"Http.{(int)statusCode}", text)
        };
    }

    public static Error FromException(Exception exception) => exception switch
    {
        OperationCanceledException => Canceled(),
        ObjectDisposedException => Canceled("The request context was closed."),
        InventoryRequestException ire when ire.Error is { } err => err,
        InventoryRequestException ire => Error.Failure("Inventory.RequestFailed", ire.Message),
        TimeoutException => Network("The request timed out. Please try again."),
        HttpRequestException hre when hre.StatusCode is { } code => FromStatusCode(code, hre.Message),
        HttpRequestException hre => Network(string.IsNullOrWhiteSpace(hre.Message)
            ? "Unable to reach the server. Check your connection and try again."
            : hre.Message),
        _ => Error.Unexpected("Unexpected.Error", string.IsNullOrWhiteSpace(exception.Message)
            ? "An unexpected error occurred."
            : exception.Message)
    };

    private static string DefaultMessageForStatus(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.BadRequest => "The request was invalid.",
        HttpStatusCode.Unauthorized => "Your session has expired. Please sign in again.",
        HttpStatusCode.Forbidden => "You do not have permission to perform this action.",
        HttpStatusCode.NotFound => "The requested item was not found.",
        HttpStatusCode.Conflict => "This action conflicts with existing data.",
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => "The request timed out. Please try again.",
        _ => "The request failed. Please try again."
    };
}

public static class ErrorOrTaskExtensions
{
    public static bool IsCanceled<T>(this ErrorOr<T> result) =>
        result.IsError && result.FirstError.NumericType == AppErrors.CanceledType;

    public static bool IsNetworkError<T>(this ErrorOr<T> result) =>
        result.IsError && result.FirstError.NumericType == AppErrors.NetworkType;

    public static string UserMessage<T>(this ErrorOr<T> result, string fallback = "The request failed. Please try again.") =>
        !result.IsError || string.IsNullOrWhiteSpace(result.FirstError.Description)
            ? fallback
            : result.FirstError.Description;

    public static async Task<ErrorOr<T>> ToResultAsync<T>(this Task<T> task, CancellationToken ct = default)
    {
        try
        {
            var value = await task.ConfigureAwait(false);
            return ct.IsCancellationRequested ? AppErrors.Canceled() : value;
        }
        catch (Exception ex)
        {
            return AppErrors.FromException(ex);
        }
    }

    public static async Task<ErrorOr<Success>> ToResultAsync(this Task task, CancellationToken ct = default)
    {
        try
        {
            await task.ConfigureAwait(false);
            return ct.IsCancellationRequested ? AppErrors.Canceled() : Result.Success;
        }
        catch (Exception ex)
        {
            return AppErrors.FromException(ex);
        }
    }

    public static async Task<ErrorOr<T>> TryAsync<T>(Func<Task<T>> operation, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return AppErrors.Canceled();
        try
        {
            var value = await operation().ConfigureAwait(false);
            return ct.IsCancellationRequested ? AppErrors.Canceled() : value;
        }
        catch (Exception ex)
        {
            return AppErrors.FromException(ex);
        }
    }

    public static async Task<ErrorOr<Success>> TryAsync(Func<Task> operation, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return AppErrors.Canceled();
        try
        {
            await operation().ConfigureAwait(false);
            return ct.IsCancellationRequested ? AppErrors.Canceled() : Result.Success;
        }
        catch (Exception ex)
        {
            return AppErrors.FromException(ex);
        }
    }
}
