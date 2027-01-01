namespace POSApp.Maui.Services;

/// <summary>
/// Cross-platform audio feedback for barcode scans.
/// Guarded so missing audio hardware or platform restrictions never throw.
/// </summary>
public sealed class SoundFeedbackService
{
    public void PlaySuccess()
    {
        try
        {
#if MACOS
            PlayMacSound("Tink", 1);
#elif WINDOWS
            _ = Task.Run(() =>
            {
                try { Console.Beep(1480, 65); } catch { }
            });
#else
            // Best-effort silent fallback on mobile targets without bundled WAV assets.
#endif
        }
        catch
        {
            // Never interrupt POS checkout on audio errors.
        }
    }

    public void PlayError()
    {
        try
        {
#if MACOS
            _ = Task.Run(async () =>
            {
                try
                {
                    PlayMacSound("Basso", 1);
                    await Task.Delay(120).ConfigureAwait(false);
                    PlayMacSound("Basso", 1);
                }
                catch { }
            });
#elif WINDOWS
            _ = Task.Run(() =>
            {
                try
                {
                    Console.Beep(420, 90);
                    Thread.Sleep(60);
                    Console.Beep(360, 120);
                }
                catch { }
            });
#else
            // Best-effort silent fallback.
#endif
        }
        catch
        {
            // Never interrupt POS checkout on audio errors.
        }
    }

#if MACOS
    private static void PlayMacSound(string name, int count)
    {
        try
        {
            for (var i = 0; i < count; i++)
            {
                using var sound = AppKit.NSSound.FromName(name);
                if (sound is not null)
                {
                    sound.Play();
                }
                else
                {
                    AppKit.NSApplication.SharedApplication.InvokeOnMainThread(() =>
                    {
                        try { AppKit.AppKitFramework.NSBeep(); } catch { }
                    });
                }
            }
        }
        catch
        {
        }
    }
#endif
}
