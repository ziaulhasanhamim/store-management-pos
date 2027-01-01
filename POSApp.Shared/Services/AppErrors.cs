using System.Diagnostics.CodeAnalysis;
using System.Net;
using BetterErrors;

namespace POSApp.Shared.Services;

/// <summary>
/// Centralized <see cref="Result"/> / <see cref="Fault"/> constructors and exception-to-result helpers
/// backed by BetterErrors 2.0.0.
/// </summary>
public static class AppErrors
{
    public static Fault Canceled(string description = "Request was canceled.") =>
        new CancelledError(description);

    public static Fault Network(string description = "Network error. Check your connection and try again.") =>
        new UnavailableError(description);

    public static Fault FromStatusCode(HttpStatusCode statusCode, string? message = null)
    {
        var text = string.IsNullOrWhiteSpace(message)
            ? DefaultMessageForStatus(statusCode)
            : message.Trim();

        return statusCode switch
        {
            HttpStatusCode.BadRequest => new ValidationError(text),
            HttpStatusCode.Unauthorized => new UnauthorizedError(text),
            HttpStatusCode.Forbidden => new ForbiddenError(text),
            HttpStatusCode.NotFound => new NotFoundError(text),
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => new TimeoutError(text),
            HttpStatusCode.Conflict => new ConflictError(text),
            HttpStatusCode.UnprocessableEntity => new UnprocessableError(text),
            >= HttpStatusCode.InternalServerError => new UnavailableError(text),
            _ => new Error(text, ErrorCode.From($"Http.{(int)statusCode}"))
        };
    }

    public static Fault FromException(Exception ex) => ex switch
    {
        OperationCanceledException => new CancelledError("Request was canceled."),
        ObjectDisposedException => new CancelledError("The request context was closed."),
        InventoryRequestException ire when ire.Fault is { } fault => fault,
        InventoryRequestException ire => new Error(ire.Message, ErrorCode.From("Inventory.RequestFailed")),
        TimeoutException => new TimeoutError("The request timed out. Please try again."),
        HttpRequestException hre when hre.StatusCode is { } code => FromStatusCode(code, hre.Message),
        HttpRequestException hre => new UnavailableError(string.IsNullOrWhiteSpace(hre.Message)
            ? "Unable to reach the server. Check your connection and try again."
            : hre.Message),
        _ => UnexpectedError.FromException(ex)
    };

    private static string DefaultMessageForStatus(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.BadRequest => "The request was invalid.",
        HttpStatusCode.Unauthorized => "Your session has expired. Please sign in again.",
        HttpStatusCode.Forbidden => "You do not have permission to perform this action.",
        HttpStatusCode.NotFound => "The requested item was not found.",
        HttpStatusCode.Conflict => "This action conflicts with existing data.",
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => "The request timed out. Please try again.",
        HttpStatusCode.UnprocessableEntity => "The request could not be processed.",
        >= HttpStatusCode.InternalServerError => "The server encountered an error. Please try again.",
        _ => "The request failed. Please try again."
    };
}

public static class ResultTaskExtensions
{
    public static bool TryGetOk<T>(this Result<T> result, [MaybeNullWhen(false)] out T value) =>
        result.TryGetValue(out value!);

    public static bool IsCanceled<T>(this Result<T> result) =>
        result.TryGetError(out var fault) && fault.IsCanceled();

    public static bool IsCanceled(this Result result) =>
        result.TryGetError(out var fault) && fault.IsCanceled();

    public static bool IsCanceled(this Fault fault) =>
        fault is CancelledError;

    public static bool IsNetworkError<T>(this Result<T> result) =>
        result.TryGetError(out var fault) && fault.IsNetworkError();

    public static bool IsNetworkError(this Result result) =>
        result.TryGetError(out var fault) && fault.IsNetworkError();

    public static bool IsNetworkError(this Fault fault) =>
        fault is UnavailableError or TimeoutError;

    public static string UserMessage<T>(this Result<T> result, string fallback = "The request failed. Please try again.") =>
        result.TryGetError(out var fault) ? fault.UserMessage(fallback) : fallback;

    public static string UserMessage(this Result result, string fallback = "The request failed. Please try again.") =>
        result.TryGetError(out var fault) ? fault.UserMessage(fallback) : fallback;

    public static string UserMessage(this Fault fault, string fallback = "The request failed. Please try again.") =>
        string.IsNullOrWhiteSpace(fault.Message) ? fallback : fault.Message;

    public static async Task<Result<T>> ToResultAsync<T>(this Task<T> task, CancellationToken ct = default)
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

    public static async Task<Result> ToResultAsync(this Task task, CancellationToken ct = default)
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

    public static async Task<Result<T>> TryAsync<T>(Func<Task<T>> operation, CancellationToken ct = default)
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

    public static async Task<Result> TryAsync(Func<Task> operation, CancellationToken ct = default)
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
