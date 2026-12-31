using System.Net;
using ErrorOr;
using POSApp.Shared.Services;

namespace POSApp.Tests.Unit.Services;

public class AppErrorsTests
{
    [Test]
    public async Task FromStatusCode_MapsStandardHttpStatuses()
    {
        await AppErrors.FromStatusCode(HttpStatusCode.BadRequest, "bad").Type.Should().BeEqualTo(ErrorType.Validation);
        await AppErrors.FromStatusCode(HttpStatusCode.Unauthorized, "unauth").Type.Should().BeEqualTo(ErrorType.Unauthorized);
        await AppErrors.FromStatusCode(HttpStatusCode.Forbidden, "forbid").Type.Should().BeEqualTo(ErrorType.Forbidden);
        await AppErrors.FromStatusCode(HttpStatusCode.NotFound, "missing").Type.Should().BeEqualTo(ErrorType.NotFound);
        await AppErrors.FromStatusCode(HttpStatusCode.Conflict, "dup").Type.Should().BeEqualTo(ErrorType.Conflict);
        await AppErrors.FromStatusCode(HttpStatusCode.RequestTimeout, "timeout").NumericType.Should().BeEqualTo(AppErrors.NetworkType);
        await AppErrors.FromStatusCode(HttpStatusCode.InternalServerError, "boom").Type.Should().BeEqualTo(ErrorType.Failure);
    }

    [Test]
    public async Task FromException_MapsCancellationAndNetworkAndInventoryErrors()
    {
        var canceled = AppErrors.FromException(new OperationCanceledException());
        await canceled.NumericType.Should().BeEqualTo(AppErrors.CanceledType);

        var disposed = AppErrors.FromException(new ObjectDisposedException("scope"));
        await disposed.NumericType.Should().BeEqualTo(AppErrors.CanceledType);

        var timeout = AppErrors.FromException(new TimeoutException());
        await timeout.NumericType.Should().BeEqualTo(AppErrors.NetworkType);

        var invWithError = AppErrors.FromException(new InventoryRequestException("conflict", Error.Conflict("Sale.Dup", "Already posted")));
        await invWithError.Type.Should().BeEqualTo(ErrorType.Conflict);
        await invWithError.Description.Should().BeEqualTo("Already posted");

        var invDefault = AppErrors.FromException(new InventoryRequestException("plain fail"));
        await invDefault.Type.Should().BeEqualTo(ErrorType.Failure);
        await invDefault.Description.Should().BeEqualTo("plain fail");

        var http404 = AppErrors.FromException(new HttpRequestException("not found", null, HttpStatusCode.NotFound));
        await http404.Type.Should().BeEqualTo(ErrorType.NotFound);
    }

    [Test]
    public async Task ToResultAsync_ReturnsValueOnSuccessAndTypedErrorOnFailure()
    {
        var ok = await Task.FromResult(42).ToResultAsync();
        await ok.IsError.Should().BeFalse();
        await ok.Value.Should().BeEqualTo(42);

        var canceled = await Task.FromException<int>(new TaskCanceledException()).ToResultAsync();
        await canceled.IsError.Should().BeTrue();
        await canceled.IsCanceled().Should().BeTrue();

        var network = await Task.FromException<string>(new HttpRequestException("offline")).ToResultAsync();
        await network.IsError.Should().BeTrue();
        await network.IsNetworkError().Should().BeTrue();
        await network.UserMessage().Should().BeEqualTo("offline");

        var unitOk = await Task.CompletedTask.ToResultAsync();
        await unitOk.IsError.Should().BeFalse();
        await unitOk.Value.Should().BeEqualTo(Result.Success);
    }

    [Test]
    public async Task TryAsync_ShortCircuitsWhenAlreadyCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var called = false;
        var res = await ErrorOrTaskExtensions.TryAsync(() =>
        {
            called = true;
            return Task.FromResult(1);
        }, cts.Token);

        await called.Should().BeFalse();
        await res.IsCanceled().Should().BeTrue();
    }
}
