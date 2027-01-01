using System.Text;
#if !UNIT_TEST
using Microsoft.Maui.ApplicationModel;
using BetterErrors;
using POSApp.Shared.Services;
#endif

namespace POSApp.Maui.Services;

/// <summary>
/// Builds and opens 1-tap WhatsApp share links with Bangladesh phone normalization.
/// </summary>
public sealed class WhatsAppShareService
{
    public static string? NormalizeBdPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var digits = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is >= '0' and <= '9')
            {
                digits.Append(ch);
            }
        }

        var s = digits.ToString();
        if (s.Length == 0)
        {
            return null;
        }

        if (s.StartsWith("00880", StringComparison.Ordinal))
        {
            s = s[2..];
        }
        else if (s.Length == 11 && s.StartsWith("01", StringComparison.Ordinal))
        {
            s = "88" + s;
        }
        else if (s.Length == 10 && s.StartsWith("1", StringComparison.Ordinal))
        {
            s = "880" + s;
        }

        return s.Length >= 10 ? s : null;
    }

    public static string BuildWhatsAppUrl(string? phone, string message)
    {
        var normalized = NormalizeBdPhone(phone);
        var encodedText = Uri.EscapeDataString(message ?? string.Empty);
        return normalized is not null
            ? $"https://wa.me/{normalized}?text={encodedText}"
            : $"https://wa.me/?text={encodedText}";
    }

#if !UNIT_TEST
    public Task<Result<bool>> OpenWhatsAppAsync(string? phone, string message) =>
        ResultTaskExtensions.TryAsync(async () =>
        {
            var url = BuildWhatsAppUrl(phone, message);
            return await Launcher.Default.OpenAsync(new Uri(url));
        });
#endif
}
