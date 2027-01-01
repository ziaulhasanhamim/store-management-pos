using Microsoft.Maui.Storage;

namespace POSApp.Maui.Services;

/// <summary>
/// Persisted per-device POS workflow &amp; printing preferences.
/// Lets cashiers choose between Super-Shop Express mode (fast card grid + quick tender)
/// and Web-Style Standard mode (search-first line table mirroring the web POS),
/// plus preferred default invoice format (A4 vs 80mm thermal).
/// </summary>
public sealed class PosPreferences
{
    private const string PosModeKey = "pos.workflow_mode";
    private const string DefaultBillFormatKey = "pos.default_bill_format";
    private const string AutoOpenBillKey = "pos.auto_open_bill";

    public const string ModeExpress = "express";
    public const string ModeStandard = "standard";
    public const string FormatA4 = "a4";
    public const string FormatThermal = "thermal";

    public event Action? Changed;

    public string PosMode
    {
        get
        {
            var raw = Preferences.Default.Get(PosModeKey, ModeExpress);
            return string.Equals(raw, ModeStandard, StringComparison.OrdinalIgnoreCase)
                ? ModeStandard
                : ModeExpress;
        }
        set
        {
            var normalized = string.Equals(value, ModeStandard, StringComparison.OrdinalIgnoreCase)
                ? ModeStandard
                : ModeExpress;
            if (PosMode == normalized) return;
            Preferences.Default.Set(PosModeKey, normalized);
            Changed?.Invoke();
        }
    }

    public bool IsExpressMode => PosMode == ModeExpress;

    public string DefaultBillFormat
    {
        get
        {
            var raw = Preferences.Default.Get(DefaultBillFormatKey, FormatA4);
            return string.Equals(raw, FormatThermal, StringComparison.OrdinalIgnoreCase)
                ? FormatThermal
                : FormatA4;
        }
        set
        {
            var normalized = string.Equals(value, FormatThermal, StringComparison.OrdinalIgnoreCase)
                ? FormatThermal
                : FormatA4;
            if (DefaultBillFormat == normalized) return;
            Preferences.Default.Set(DefaultBillFormatKey, normalized);
            Changed?.Invoke();
        }
    }

    public bool AutoOpenBillOnSale
    {
        get => Preferences.Default.Get(AutoOpenBillKey, true);
        set
        {
            if (AutoOpenBillOnSale == value) return;
            Preferences.Default.Set(AutoOpenBillKey, value);
            Changed?.Invoke();
        }
    }
}
