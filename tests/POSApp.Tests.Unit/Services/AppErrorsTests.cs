using System.Net;
using BetterErrors;
using POSApp.Shared.Services;

namespace POSApp.Tests.Unit.Services;

public class AppErrorsTests
{
    [Test]
    public async Task FromStatusCode_MapsStandardHttpStatuses()
    {
        await (AppErrors.FromStatusCode(HttpStatusCode.BadRequest, "bad") is ValidationError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.Unauthorized, "unauth") is UnauthorizedError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.Forbidden, "forbid") is ForbiddenError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.NotFound, "missing") is NotFoundError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.Conflict, "dup") is ConflictError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.UnprocessableEntity, "invalid") is UnprocessableError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.RequestTimeout, "timeout") is TimeoutError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.GatewayTimeout, "gw timeout") is TimeoutError).Should().BeTrue();
        await (AppErrors.FromStatusCode(HttpStatusCode.InternalServerError, "boom") is UnavailableError).Should().BeTrue();
        await (AppErrors.FromStatusCode((HttpStatusCode)418, "teapot") is Error).Should().BeTrue();
    }

    [Test]
    public async Task FromException_MapsCancellationAndNetworkAndInventoryErrors()
    {
        var canceled = AppErrors.FromException(new OperationCanceledException());
        await canceled.IsCanceled().Should().BeTrue();

        var disposed = AppErrors.FromException(new ObjectDisposedException("scope"));
        await disposed.IsCanceled().Should().BeTrue();

        var timeout = AppErrors.FromException(new TimeoutException());
        await (timeout is TimeoutError).Should().BeTrue();
        await timeout.IsNetworkError().Should().BeTrue();

        var invWithFault = AppErrors.FromException(new InventoryRequestException("conflict", new ConflictError("Already posted", ErrorCode.From("Sale.Dup"))));
        await (invWithFault is ConflictError).Should().BeTrue();
        await invWithFault.Message.Should().BeEqualTo("Already posted");

        var invDefault = AppErrors.FromException(new InventoryRequestException("plain fail"));
        await (invDefault is Error).Should().BeTrue();
        await invDefault.Message.Should().BeEqualTo("plain fail");

        var http404 = AppErrors.FromException(new HttpRequestException("not found", null, HttpStatusCode.NotFound));
        await (http404 is NotFoundError).Should().BeTrue();
    }

    [Test]
    public async Task ToResultAsync_ReturnsValueOnSuccessAndTypedErrorOnFailure()
    {
        var ok = await Task.FromResult(42).ToResultAsync();
        await ok.IsSuccess.Should().BeTrue();
        await ok.TryGetValue(out int okValue).Should().BeTrue();
        await okValue.Should().BeEqualTo(42);

        var canceled = await Task.FromException<int>(new TaskCanceledException()).ToResultAsync();
        await canceled.IsFailure.Should().BeTrue();
        await canceled.IsCanceled().Should().BeTrue();

        var network = await Task.FromException<string>(new HttpRequestException("offline")).ToResultAsync();
        await network.IsFailure.Should().BeTrue();
        await network.IsNetworkError().Should().BeTrue();
        await network.UserMessage().Should().BeEqualTo("offline");

        var unitOk = await Task.CompletedTask.ToResultAsync();
        await unitOk.IsSuccess.Should().BeTrue();
        await unitOk.IsFailure.Should().BeFalse();
    }

    [Test]
    public async Task TryAsync_ShortCircuitsWhenAlreadyCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var called = false;
        var res = await ResultTaskExtensions.TryAsync(() =>
        {
            called = true;
            return Task.FromResult(1);
        }, cts.Token);

        await called.Should().BeFalse();
        await res.IsCanceled().Should().BeTrue();
    }
}
