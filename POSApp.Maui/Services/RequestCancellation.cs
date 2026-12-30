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
}
