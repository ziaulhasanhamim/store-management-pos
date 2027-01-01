using Microsoft.Maui.ApplicationModel;

namespace POSApp.Maui.Services;

/// <summary>
/// Safe main-thread dispatcher wrapper so UI components stay free of catch blocks.
/// </summary>
internal static class UiDispatch
{
    public static void OnMainThread(Action action)
    {
        try
        {
            if (MainThread.IsMainThread)
            {
                action();
            }
            else
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[ui-dispatch] {ex}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-dispatch] {ex}");
        }
    }

    public static void SafeDispose(IDisposable? disposable)
    {
        if (disposable is null) return;
        try
        {
            disposable.Dispose();
        }
        catch
        {
        }
    }
}
