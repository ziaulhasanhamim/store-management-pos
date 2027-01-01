using System.Globalization;
using System.Text;

namespace POSApp.Maui.Services;

public enum BarcodeScanKind
{
    Product,
    Receipt
}

public sealed record BarcodeScanResult(
    BarcodeScanKind Kind,
    string Code,
    decimal Quantity,
    int? ReceiptId = null);

/// <summary>
/// Parses POS search/scanner input including quantity multipliers (<c>5*88012345</c>, <c>2.5xITEM01</c>)
/// and receipt barcodes (<c>POS 1234</c>, <c>POS-1234</c>, <c>pos 1234</c>).
/// </summary>
public static class BarcodeWedgeParser
{
    public static BarcodeScanResult? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();

        // Check receipt barcode first: "POS 1234", "POS-1234", "pos 1234"
        if (TryParseReceiptId(trimmed, out var receiptId))
        {
            return new BarcodeScanResult(
                BarcodeScanKind.Receipt,
                trimmed.ToUpperInvariant(),
                Quantity: 1m,
                ReceiptId: receiptId);
        }

        // Check qty*barcode or qtyxbarcode (supporting decimals like 2.5*ITEM01)
        var sepIdx = trimmed.IndexOfAny(['*', 'x', 'X']);
        if (sepIdx > 0 && sepIdx < trimmed.Length - 1)
        {
            var qtyPart = trimmed[..sepIdx].Trim();
            var codePart = trimmed[(sepIdx + 1)..].Trim();

            if (codePart.Length > 0
                && decimal.TryParse(qtyPart, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var qty)
                && qty > 0m)
            {
                return new BarcodeScanResult(BarcodeScanKind.Product, codePart, qty);
            }
        }

        return new BarcodeScanResult(BarcodeScanKind.Product, trimmed, Quantity: 1m);
    }

    public static bool TryParseReceiptId(string? raw, out int receiptId)
    {
        receiptId = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var s = raw.Trim();
        if (s.Length < 5)
        {
            return false;
        }

        if (!s.StartsWith("POS", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sep = s[3];
        if (sep is not (' ' or '-'))
        {
            return false;
        }

        var idPart = s[4..].Trim();
        if (idPart.Length == 0)
        {
            return false;
        }

        foreach (var ch in idPart)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out receiptId) && receiptId > 0;
    }
}

/// <summary>
/// Detects rapid HID keyboard-wedge barcode bursts (&lt; 45ms/char, min length 4, terminated by CR/LF).
/// </summary>
public sealed class BarcodeWedgeDetector
{
    public const double DefaultMaxIntervalMs = 45.0;
    public const int DefaultMinLength = 4;

    private readonly StringBuilder _buffer = new();
    private readonly double _maxIntervalMs;
    private readonly int _minLength;
    private long? _lastTimestampMs;
    private bool _burstValid = true;

    public BarcodeWedgeDetector(double maxIntervalMs = DefaultMaxIntervalMs, int minLength = DefaultMinLength)
    {
        _maxIntervalMs = maxIntervalMs;
        _minLength = minLength;
    }

    /// <summary>
    /// Feeds a character and its arrival timestamp (in ms). Returns the complete scanned payload
    /// when CR/LF terminates a valid rapid burst; otherwise <c>null</c>.
    /// </summary>
    public string? ProcessChar(char ch, long timestampMs)
    {
        if (ch is '\r' or '\n')
        {
            var result = _burstValid && _buffer.Length >= _minLength
                ? _buffer.ToString().Trim()
                : null;
            Reset();
            return string.IsNullOrEmpty(result) ? null : result;
        }

        if (char.IsControl(ch))
        {
            return null;
        }

        if (_lastTimestampMs is { } prev)
        {
            var delta = timestampMs - prev;
            if (delta < 0 || delta >= _maxIntervalMs)
            {
                // Too slow for a wedge scanner; start a fresh candidate burst with this character.
                _buffer.Clear();
                _burstValid = true;
            }
        }

        _buffer.Append(ch);
        _lastTimestampMs = timestampMs;
        return null;
    }

    public void Reset()
    {
        _buffer.Clear();
        _lastTimestampMs = null;
        _burstValid = true;
    }
}
