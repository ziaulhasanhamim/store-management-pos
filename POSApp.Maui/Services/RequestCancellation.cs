using MauiReactor;

namespace POSApp.Maui.Services;

/// <summary>
/// Safe <see cref="CancellationTokenSource"/> lifecycle helper for async HTTP and debounce flows.
/// Cancels superseded sources without disposing them from the caller so in-flight requests never
/// hit <see cref="ObjectDisposedException"/>; only the owning async task disposes its own source
/// in its <c>finally</c> block via <see cref="ReleaseOwned"/>.
/// </summary>
internal static class RequestCancellation
{
    public static CancellationTokenSource Replace(Ref<CancellationTokenSource?> slot, out CancellationToken token)
    {
        var next = new CancellationTokenSource();
        token = next.Token;

        var prev = slot.Current;
        slot.Current = next;
        CancelOnly(prev);

        return next;
    }

    public static void CancelSlot(Ref<CancellationTokenSource?> slot)
    {
        var prev = slot.Current;
        slot.Current = null;
        CancelOnly(prev);
    }

    public static void CancelOnly(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            if (!cts.IsCancellationRequested)
            {
                cts.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }
    }

    public static void ReleaseOwned(Ref<CancellationTokenSource?> slot, CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        if (ReferenceEquals(slot.Current, cts))
        {
            slot.Current = null;
        }

        DisposeOwned(cts);
    }

    public static void DisposeOwned(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Waits for <paramref name="delayMs"/> without throwing <see cref="TaskCanceledException"/>
    /// when <paramref name="token"/> is cancelled. Returns <c>true</c> if the full delay elapsed.
    /// </summary>
    public static async Task<bool> DelayAsync(int delayMs, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return false;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = token.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false), tcs);
        var delayTask = Task.Delay(delayMs);
        var winner = await Task.WhenAny(delayTask, tcs.Task).ConfigureAwait(false);
        return ReferenceEquals(winner, delayTask) && !token.IsCancellationRequested;
    }
}
