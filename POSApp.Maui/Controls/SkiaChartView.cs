using System.Globalization;
using MauiReactor;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Resources.Styles;
using Font = Microsoft.Maui.Graphics.Font;
using GraphicsViewControl = Microsoft.Maui.Controls.GraphicsView;
using HorizontalAlignment = Microsoft.Maui.Graphics.HorizontalAlignment;
using VerticalAlignment = Microsoft.Maui.Graphics.VerticalAlignment;

namespace POSApp.Maui.Controls;

public sealed record SkiaChartDatum(string Label, double Value, Color? Color = null);

public sealed record SkiaChartSeries(string Name, Color Color, IReadOnlyList<double> Values);

internal static class SkiaChartPalette
{
    public static readonly Color[] Series =
    [
        Color.FromArgb("#2563EB"),
        Color.FromArgb("#059669"),
        Color.FromArgb("#D97706"),
        Color.FromArgb("#7C3AED"),
        Color.FromArgb("#0891B2"),
        Color.FromArgb("#DC2626"),
        Color.FromArgb("#4F46E5"),
        Color.FromArgb("#65A30D")
    ];

    public static string CompactNumber(double val)
    {
        var abs = Math.Abs(val);
        if (abs >= 1_000_000) return $"{val / 1_000_000:0.#}M";
        if (abs >= 1_000) return $"{val / 1_000:0.#}K";
        return abs >= 100 ? val.ToString("0", CultureInfo.InvariantCulture) : val.ToString("0.#", CultureInfo.InvariantCulture);
    }

    public static void DrawEmpty(ICanvas canvas, RectF dirtyRect, string text)
    {
        canvas.FontColor = BrandTheme.TextMuted;
        canvas.FontSize = 12f;
        canvas.Font = Font.Default;
        canvas.DrawString(text, dirtyRect, HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    public static string Ellipsize(string s, int maxLen) =>
        s.Length <= maxLen ? s : string.Concat(s.AsSpan(0, Math.Max(1, maxLen - 1)), "…");
}

internal sealed class SkiaBarChartDrawable : IDrawable
{
    public IReadOnlyList<SkiaChartDatum> Items { get; set; } = [];
    public string EmptyText { get; set; } = "No chart data";
    public string ValuePrefix { get; set; } = string.Empty;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var w = dirtyRect.Width;
        var h = dirtyRect.Height;
        if (w <= 4 || h <= 4) return;
        if (Items.Count == 0)
        {
            SkiaChartPalette.DrawEmpty(canvas, dirtyRect, EmptyText);
            return;
        }

        const float padL = 48f, padR = 14f, padT = 22f, padB = 28f;
        var plotW = Math.Max(20f, w - padL - padR);
        var plotH = Math.Max(20f, h - padT - padB);

        var topVal = Math.Max(1e-6, Items.Max(i => i.Value));
        var hasNeg = Items.Any(i => i.Value < 0);
        var minVal = hasNeg ? Items.Min(i => i.Value) : 0.0;
        var span = Math.Max(1e-6, topVal - minVal);
        var zeroY = padT + (float)(topVal / span * plotH);

        canvas.StrokeColor = BrandTheme.CardBorder;
        canvas.StrokeSize = 1f;
        canvas.Font = Font.Default;
        canvas.FontSize = 10f;
        canvas.FontColor = BrandTheme.TextMuted;

        for (var i = 0; i <= 3; i++)
        {
            var frac = i / 3f;
            var y = padT + frac * plotH;
            canvas.DrawLine(padL, y, w - padR, y);
            var tickVal = minVal + (1.0 - frac) * span;
            canvas.DrawString(ValuePrefix + SkiaChartPalette.CompactNumber(tickVal), 2f, y - 8f, padL - 8f, 16f, HorizontalAlignment.Right, VerticalAlignment.Center);
        }

        if (hasNeg)
        {
            canvas.StrokeColor = BrandTheme.TextMuted;
            canvas.DrawLine(padL, zeroY, w - padR, zeroY);
        }

        var slotW = plotW / Items.Count;
        var barW = Math.Clamp(slotW * 0.62f, 6f, 44f);
        var maxLabels = Math.Max(1, (int)(plotW / 44f));
        var labelStep = Math.Max(1, (int)Math.Ceiling((double)Items.Count / maxLabels));

        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var cx = padL + i * slotW + slotW / 2f;
            var x = cx - barW / 2f;
            var barColor = item.Color ?? (item.Value < 0 ? BrandTheme.Danger : SkiaChartPalette.Series[i % SkiaChartPalette.Series.Length]);

            var valY = padT + (float)((topVal - item.Value) / span * plotH);
            var rectTop = Math.Min(zeroY, valY);
            var rectBottom = Math.Max(zeroY, valY);
            canvas.FillColor = barColor;
            canvas.FillRoundedRectangle(x, rectTop, barW, Math.Max(2f, rectBottom - rectTop), 4f);

            if (Items.Count <= 12 && Math.Abs(item.Value) > 0.001)
            {
                canvas.Font = Font.DefaultBold;
                canvas.FontSize = 9.5f;
                canvas.FontColor = BrandTheme.TextPrimary;
                var callout = ValuePrefix + SkiaChartPalette.CompactNumber(item.Value);
                var calloutY = item.Value >= 0 ? rectTop - 16f : rectBottom + 2f;
                canvas.DrawString(callout, cx - 32f, calloutY, 64f, 14f, HorizontalAlignment.Center, VerticalAlignment.Center);
            }

            if (i % labelStep == 0 || i == Items.Count - 1)
            {
                canvas.Font = Font.Default;
                canvas.FontSize = 10f;
                canvas.FontColor = BrandTheme.TextMuted;
                canvas.DrawString(SkiaChartPalette.Ellipsize(item.Label, 10), cx - 28f, h - 22f, 56f, 18f, HorizontalAlignment.Center, VerticalAlignment.Center);
            }
        }
    }
}

internal sealed class SkiaHorizontalBarChartDrawable : IDrawable
{
    public IReadOnlyList<SkiaChartDatum> Items { get; set; } = [];
    public string EmptyText { get; set; } = "No chart data";
    public string ValuePrefix { get; set; } = string.Empty;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var w = dirtyRect.Width;
        var h = dirtyRect.Height;
        if (w <= 4 || h <= 4) return;
        if (Items.Count == 0)
        {
            SkiaChartPalette.DrawEmpty(canvas, dirtyRect, EmptyText);
            return;
        }

        const float padL = 124f, padR = 66f, padT = 8f, padB = 8f;
        var plotW = Math.Max(30f, w - padL - padR);
        var plotH = Math.Max(20f, h - padT - padB);
        var maxVal = Math.Max(1e-6, Items.Max(i => Math.Abs(i.Value)));
        var rowH = plotH / Items.Count;
        var barH = Math.Clamp(rowH * 0.56f, 8f, 22f);

        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var cy = padT + i * rowH + rowH / 2f;
            var yTop = cy - barH / 2f;
            var color = item.Color ?? SkiaChartPalette.Series[i % SkiaChartPalette.Series.Length];

            canvas.Font = Font.Default;
            canvas.FontSize = 11f;
            canvas.FontColor = BrandTheme.TextSecondary;
            canvas.DrawString(SkiaChartPalette.Ellipsize(item.Label, 17), 2f, cy - 10f, padL - 10f, 20f, HorizontalAlignment.Right, VerticalAlignment.Center);

            canvas.FillColor = BrandTheme.SurfaceSubtle;
            canvas.FillRoundedRectangle(padL, yTop, plotW, barH, 4f);

            var fillW = Math.Max(4f, (float)(Math.Abs(item.Value) / maxVal) * plotW);
            canvas.FillColor = color;
            canvas.FillRoundedRectangle(padL, yTop, fillW, barH, 4f);

            canvas.Font = Font.DefaultBold;
            canvas.FontSize = 10.5f;
            canvas.FontColor = BrandTheme.TextPrimary;
            canvas.DrawString(ValuePrefix + SkiaChartPalette.CompactNumber(item.Value), padL + plotW + 8f, cy - 10f, padR - 10f, 20f, HorizontalAlignment.Left, VerticalAlignment.Center);
        }
    }
}

internal sealed class SkiaLineChartDrawable : IDrawable
{
    public IReadOnlyList<string> Labels { get; set; } = [];
    public IReadOnlyList<SkiaChartSeries> Series { get; set; } = [];
    public string EmptyText { get; set; } = "No chart data";
    public string ValuePrefix { get; set; } = string.Empty;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var w = dirtyRect.Width;
        var h = dirtyRect.Height;
        var allVals = Series.SelectMany(s => s.Values).ToArray();
        if (w <= 4 || h <= 4) return;
        if (Series.Count == 0 || allVals.Length == 0)
        {
            SkiaChartPalette.DrawEmpty(canvas, dirtyRect, EmptyText);
            return;
        }

        const float padL = 48f, padR = 16f, padT = 26f, padB = 28f;
        var plotW = Math.Max(20f, w - padL - padR);
        var plotH = Math.Max(20f, h - padT - padB);
        var minVal = Math.Min(0.0, allVals.Min());
        var maxVal = Math.Max(minVal + 1.0, allVals.Max());
        var span = maxVal - minVal;

        var lx = padL;
        canvas.Font = Font.DefaultBold;
        canvas.FontSize = 10f;
        foreach (var s in Series)
        {
            canvas.FillColor = s.Color;
            canvas.FillCircle(lx + 4f, 10f, 3.5f);
            canvas.FontColor = BrandTheme.TextSecondary;
            canvas.DrawString(s.Name, lx + 12f, 2f, 110f, 16f, HorizontalAlignment.Left, VerticalAlignment.Center);
            lx += Math.Max(64f, s.Name.Length * 7f + 26f);
        }

        canvas.StrokeColor = BrandTheme.CardBorder;
        canvas.StrokeSize = 1f;
        canvas.Font = Font.Default;
        canvas.FontColor = BrandTheme.TextMuted;
        for (var i = 0; i <= 3; i++)
        {
            var frac = i / 3f;
            var y = padT + frac * plotH;
            canvas.DrawLine(padL, y, w - padR, y);
            var tickVal = minVal + (1.0 - frac) * span;
            canvas.DrawString(ValuePrefix + SkiaChartPalette.CompactNumber(tickVal), 2f, y - 8f, padL - 8f, 16f, HorizontalAlignment.Right, VerticalAlignment.Center);
        }

        foreach (var s in Series)
        {
            if (s.Values.Count == 0) continue;
            canvas.StrokeColor = s.Color;
            canvas.StrokeSize = 2.2f;
            canvas.FillColor = s.Color;

            var count = s.Values.Count;
            var path = new PathF();
            for (var i = 0; i < count; i++)
            {
                var x = count == 1 ? padL + plotW / 2f : padL + (float)i / (count - 1) * plotW;
                var y = padT + (float)((maxVal - s.Values[i]) / span * plotH);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }

            if (count == 1)
            {
                var x = padL + plotW / 2f;
                var y = padT + (float)((maxVal - s.Values[0]) / span * plotH);
                canvas.FillCircle(x, y, 4f);
            }
            else
            {
                canvas.DrawPath(path);
                if (count <= 16)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var x = padL + (float)i / (count - 1) * plotW;
                        var y = padT + (float)((maxVal - s.Values[i]) / span * plotH);
                        canvas.FillCircle(x, y, 2.8f);
                    }
                }
            }
        }

        if (Labels.Count > 0)
        {
            var maxLabels = Math.Max(1, (int)(plotW / 54f));
            var step = Math.Max(1, (int)Math.Ceiling((double)Labels.Count / maxLabels));
            for (var i = 0; i < Labels.Count; i += step)
            {
                var x = Labels.Count == 1 ? padL + plotW / 2f : padL + (float)i / (Labels.Count - 1) * plotW;
                canvas.DrawString(SkiaChartPalette.Ellipsize(Labels[i], 9), x - 28f, h - 22f, 56f, 18f, HorizontalAlignment.Center, VerticalAlignment.Center);
            }
        }
    }
}

internal sealed class SkiaDonutChartDrawable : IDrawable
{
    public IReadOnlyList<SkiaChartDatum> Items { get; set; } = [];
    public string EmptyText { get; set; } = "No chart data";
    public string CenterLabel { get; set; } = string.Empty;
    public string CenterValue { get; set; } = string.Empty;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var w = dirtyRect.Width;
        var h = dirtyRect.Height;
        if (w <= 4 || h <= 4) return;

        var positive = Items.Where(i => i.Value > 0).ToArray();
        var total = positive.Sum(i => i.Value);
        if (positive.Length == 0 || total <= 0)
        {
            SkiaChartPalette.DrawEmpty(canvas, dirtyRect, EmptyText);
            return;
        }

        var showSideLegend = w >= 280f;
        var ringAreaW = showSideLegend ? Math.Min(h, w * 0.46f) : Math.Min(w, h);
        var radius = Math.Max(20f, ringAreaW * 0.36f);
        var strokeW = Math.Max(10f, radius * 0.36f);
        var cx = showSideLegend ? ringAreaW / 2f + 8f : w / 2f;
        var cy = h / 2f;

        canvas.StrokeSize = strokeW;
        canvas.StrokeLineCap = LineCap.Butt;

        var startDeg = 90f;
        for (var i = 0; i < positive.Length; i++)
        {
            var sweepDeg = (float)(positive[i].Value / total * 360.0);
            var endDeg = startDeg - Math.Max(1f, sweepDeg - (positive.Length > 1 ? 1.5f : 0f));
            canvas.StrokeColor = positive[i].Color ?? SkiaChartPalette.Series[i % SkiaChartPalette.Series.Length];
            canvas.DrawArc(cx - radius, cy - radius, radius * 2f, radius * 2f, startDeg, endDeg, clockwise: true, closed: false);
            startDeg -= sweepDeg;
        }

        if (!string.IsNullOrEmpty(CenterValue))
        {
            canvas.Font = Font.DefaultBold;
            canvas.FontSize = 12.5f;
            canvas.FontColor = BrandTheme.TextPrimary;
            canvas.DrawString(CenterValue, cx - radius, cy - 12f, radius * 2f, 16f, HorizontalAlignment.Center, VerticalAlignment.Center);
        }
        if (!string.IsNullOrEmpty(CenterLabel))
        {
            canvas.Font = Font.Default;
            canvas.FontSize = 9.5f;
            canvas.FontColor = BrandTheme.TextMuted;
            canvas.DrawString(CenterLabel, cx - radius, cy + 2f, radius * 2f, 14f, HorizontalAlignment.Center, VerticalAlignment.Center);
        }

        if (showSideLegend)
        {
            var lx = ringAreaW + 22f;
            var maxLegend = Math.Min(positive.Length, 7);
            var rowH = Math.Min(22f, (h - 16f) / Math.Max(1, maxLegend));
            var startY = (h - rowH * maxLegend) / 2f;
            var legendW = Math.Max(60f, w - lx - 48f);

            for (var i = 0; i < maxLegend; i++)
            {
                var y = startY + i * rowH;
                var c = positive[i].Color ?? SkiaChartPalette.Series[i % SkiaChartPalette.Series.Length];
                canvas.FillColor = c;
                canvas.FillCircle(lx + 4f, y + rowH / 2f, 4f);

                canvas.Font = Font.Default;
                canvas.FontSize = 11f;
                canvas.FontColor = BrandTheme.TextSecondary;
                canvas.DrawString(SkiaChartPalette.Ellipsize(positive[i].Label, 18), lx + 14f, y, legendW, rowH, HorizontalAlignment.Left, VerticalAlignment.Center);

                canvas.Font = Font.DefaultBold;
                canvas.FontSize = 10.5f;
                canvas.FontColor = BrandTheme.TextPrimary;
                var pct = positive[i].Value / total * 100.0;
                canvas.DrawString($"{pct:0.#}%", w - 46f, y, 40f, rowH, HorizontalAlignment.Right, VerticalAlignment.Center);
            }
        }
    }
}

public sealed class SkiaBarChart : View<GraphicsViewControl>
{
    private readonly IReadOnlyList<SkiaChartDatum> _items;
    private readonly string _valuePrefix;
    private readonly string _emptyText;

    public SkiaBarChart(IReadOnlyList<SkiaChartDatum> items, double height = 220, string valuePrefix = "", string emptyText = "No data")
    {
        _items = items;
        _valuePrefix = valuePrefix;
        _emptyText = emptyText;
        this.HeightRequest(height);
        this.HFill();
    }

    protected override void OnMount() { base.OnMount(); Sync(); }
    protected override void OnUpdate() { base.OnUpdate(); Sync(); }

    private void Sync()
    {
        if (NativeControl is not { } gv) return;
        var drawable = gv.Drawable as SkiaBarChartDrawable ?? new SkiaBarChartDrawable();
        drawable.Items = _items;
        drawable.ValuePrefix = _valuePrefix;
        drawable.EmptyText = _emptyText;
        gv.Drawable = drawable;
        gv.Invalidate();
    }
}

public sealed class SkiaHorizontalBarChart : View<GraphicsViewControl>
{
    private readonly IReadOnlyList<SkiaChartDatum> _items;
    private readonly string _valuePrefix;
    private readonly string _emptyText;

    public SkiaHorizontalBarChart(IReadOnlyList<SkiaChartDatum> items, double height = 220, string valuePrefix = "", string emptyText = "No data")
    {
        _items = items;
        _valuePrefix = valuePrefix;
        _emptyText = emptyText;
        this.HeightRequest(height);
        this.HFill();
    }

    protected override void OnMount() { base.OnMount(); Sync(); }
    protected override void OnUpdate() { base.OnUpdate(); Sync(); }

    private void Sync()
    {
        if (NativeControl is not { } gv) return;
        var drawable = gv.Drawable as SkiaHorizontalBarChartDrawable ?? new SkiaHorizontalBarChartDrawable();
        drawable.Items = _items;
        drawable.ValuePrefix = _valuePrefix;
        drawable.EmptyText = _emptyText;
        gv.Drawable = drawable;
        gv.Invalidate();
    }
}

public sealed class SkiaLineChart : View<GraphicsViewControl>
{
    private readonly IReadOnlyList<string> _labels;
    private readonly IReadOnlyList<SkiaChartSeries> _series;
    private readonly string _valuePrefix;
    private readonly string _emptyText;

    public SkiaLineChart(IReadOnlyList<string> labels, IReadOnlyList<SkiaChartSeries> series, double height = 220, string valuePrefix = "", string emptyText = "No data")
    {
        _labels = labels;
        _series = series;
        _valuePrefix = valuePrefix;
        _emptyText = emptyText;
        this.HeightRequest(height);
        this.HFill();
    }

    protected override void OnMount() { base.OnMount(); Sync(); }
    protected override void OnUpdate() { base.OnUpdate(); Sync(); }

    private void Sync()
    {
        if (NativeControl is not { } gv) return;
        var drawable = gv.Drawable as SkiaLineChartDrawable ?? new SkiaLineChartDrawable();
        drawable.Labels = _labels;
        drawable.Series = _series;
        drawable.ValuePrefix = _valuePrefix;
        drawable.EmptyText = _emptyText;
        gv.Drawable = drawable;
        gv.Invalidate();
    }
}

public sealed class SkiaDonutChart : View<GraphicsViewControl>
{
    private readonly IReadOnlyList<SkiaChartDatum> _items;
    private readonly string _centerLabel;
    private readonly string _centerValue;
    private readonly string _emptyText;

    public SkiaDonutChart(IReadOnlyList<SkiaChartDatum> items, double height = 200, string centerLabel = "", string centerValue = "", string emptyText = "No data")
    {
        _items = items;
        _centerLabel = centerLabel;
        _centerValue = centerValue;
        _emptyText = emptyText;
        this.HeightRequest(height);
        this.HFill();
    }

    protected override void OnMount() { base.OnMount(); Sync(); }
    protected override void OnUpdate() { base.OnUpdate(); Sync(); }

    private void Sync()
    {
        if (NativeControl is not { } gv) return;
        var drawable = gv.Drawable as SkiaDonutChartDrawable ?? new SkiaDonutChartDrawable();
        drawable.Items = _items;
        drawable.CenterLabel = _centerLabel;
        drawable.CenterValue = _centerValue;
        drawable.EmptyText = _emptyText;
        gv.Drawable = drawable;
        gv.Invalidate();
    }
}
