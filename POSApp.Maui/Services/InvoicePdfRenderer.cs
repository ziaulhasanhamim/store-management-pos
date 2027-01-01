using System.Globalization;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using SkiaSharp;

namespace POSApp.Maui.Services;

public sealed record ReportKpiCard(string Label, string Value, string? Sub = null);

public sealed record ReportPrintDocument(
    string Title,
    string Subtitle,
    string FilterStrip,
    IReadOnlyList<ReportKpiCard> Kpis,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<bool>? RightAlign = null,
    IReadOnlyList<float>? ColumnWeights = null,
    bool Landscape = false);

/// <summary>
/// Pure-SkiaSharp vector PDF generator for A4 invoices, 80mm thermal receipts,
/// purchase receipts, thermal barcode rolls, party ledger statements, and report tables.
/// </summary>
public static class InvoicePdfRenderer
{
    private const float A4Width = 595.28f;
    private const float A4Height = 841.89f;
    private const float A4Margin = 36f;
    private const float ThermalWidth = 226.77f; // 80mm in points
    private const float ThermalMargin = 10f;
    private const float MmToPt = 72f / 25.4f;

    private static readonly SKColor InkBlack = SKColor.Parse("#0F172A");
    private static readonly SKColor InkDark = SKColor.Parse("#1E293B");
    private static readonly SKColor InkMuted = SKColor.Parse("#475569");
    private static readonly SKColor InkLight = SKColor.Parse("#64748B");
    private static readonly SKColor AccentSky = SKColor.Parse("#0284C7");
    private static readonly SKColor AccentSkyLight = SKColor.Parse("#38BDF8");
    private static readonly SKColor AccentSkyBg = SKColor.Parse("#F0F9FF");
    private static readonly SKColor AccentSkyBorder = SKColor.Parse("#BAE6FD");
    private static readonly SKColor DangerRed = SKColor.Parse("#B91C1C");
    private static readonly SKColor DangerBg = SKColor.Parse("#FEF2F2");
    private static readonly SKColor SuccessGreen = SKColor.Parse("#047857");
    private static readonly SKColor AmberWarn = SKColor.Parse("#B45309");
    private static readonly SKColor RuleLight = SKColor.Parse("#E2E8F0");
    private static readonly SKColor RuleMed = SKColor.Parse("#94A3B8");
    private static readonly SKColor ZebraBg = SKColor.Parse("#F8FAFC");

    private static readonly Lazy<SKTypeface> LazyRegularFace = new(() =>
        SKTypeface.FromFamilyName("Helvetica", SKFontStyle.Normal) ?? SKTypeface.Default);
    private static readonly Lazy<SKTypeface> LazyBoldFace = new(() =>
        SKTypeface.FromFamilyName("Helvetica", SKFontStyle.Bold) ?? SKTypeface.Default);
    private static readonly Lazy<SKTypeface> LazyMonoFace = new(() =>
        SKTypeface.FromFamilyName("Menlo", SKFontStyle.Normal)
        ?? SKTypeface.FromFamilyName("Courier New", SKFontStyle.Normal)
        ?? SKTypeface.Default);
    private static readonly Lazy<SKTypeface> LazyMonoBoldFace = new(() =>
        SKTypeface.FromFamilyName("Menlo", SKFontStyle.Bold)
        ?? SKTypeface.FromFamilyName("Courier New", SKFontStyle.Bold)
        ?? SKTypeface.Default);

    private static readonly Lazy<SKImage?> LazyLogoImage = new(LoadLogoImage);

    [ThreadStatic] private static SKPaint? s_textPaint;
    [ThreadStatic] private static SKPaint? s_strokePaint;

    private static SKTypeface RegularFace => LazyRegularFace.Value;
    private static SKTypeface BoldFace => LazyBoldFace.Value;
    private static SKTypeface MonoFace => LazyMonoFace.Value;
    private static SKTypeface MonoBoldFace => LazyMonoBoldFace.Value;

    private static SKImage? LoadLogoImage()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            string[] candidates =
            [
                Path.Combine(baseDir, "app_logo.png"),
                Path.Combine(baseDir, "..", "Resources", "app_logo.png"),
                Path.Combine(baseDir, "Resources", "Images", "app_logo.png")
            ];
            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    var bytes = File.ReadAllBytes(path);
                    using var data = SKData.CreateCopy(bytes);
                    return SKImage.FromEncodedData(data);
                }
            }
        }
        catch
        {
            // Logo is optional.
        }
        return null;
    }

    private static DateTimeOffset ToStoreTime(DateTimeOffset value, AppCustomizationSettings? profile)
    {
        var tzId = profile?.BusinessTimeZone;
        if (!string.IsNullOrWhiteSpace(tzId))
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(tzId.Trim());
                return TimeZoneInfo.ConvertTime(value, tz);
            }
            catch
            {
                // Fall back to local time if server timezone ID is unavailable on this OS.
            }
        }
        return value.ToLocalTime();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1. SALE BILL — FULL A4 INVOICE (matches Bill.razor 1:1)
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderSaleBillA4(
        SaleBill bill,
        AppCustomizationSettings? profile,
        AppBrandConfig brand,
        string currency)
    {
        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        var contentW = A4Width - A4Margin * 2;
        var storeName = ResolveStoreName(profile, brand);
        var showBreakdown = profile?.ShowPaymentBreakdownOnBill ?? true;
        var footer = !string.IsNullOrWhiteSpace(profile?.InvoiceFooter)
            ? profile.InvoiceFooter.Trim()
            : "Thank you for your business.";

        var collectedPayments = bill.Payments
            .Where(p => p.Method != PaymentMethod.CashOnDelivery)
            .GroupBy(p => p.Method)
            .Select(g => (Method: g.Key, Amount: g.Sum(x => x.Amount)))
            .Where(g => g.Amount != 0)
            .ToArray();
        var collectedPaid = collectedPayments.Sum(p => p.Amount);
        var codAmount = bill.IsPendingDelivery
            ? bill.PendingCodAmount
            : bill.Payments.Where(p => p.Method == PaymentMethod.CashOnDelivery).Sum(p => p.Amount);
        var presentDue = bill.IsPendingDelivery
            ? Math.Max(0m, bill.Total + bill.PreviousDue - collectedPaid - codAmount)
            : (bill.IsDeliveryReturned || bill.IsVoided)
                ? bill.PreviousDue
                : bill.Total + bill.PreviousDue - bill.Paid;

        using var fStore = new SKFont(BoldFace, 19);
        using var fSub = new SKFont(BoldFace, 9);
        using var fBody = new SKFont(RegularFace, 8.5f);
        using var fBodyBold = new SKFont(BoldFace, 8.5f);
        using var fSmall = new SKFont(RegularFace, 7.5f);
        using var fSmallBold = new SKFont(BoldFace, 7.5f);
        using var fInvTitle = new SKFont(BoldFace, 18);
        using var fCustTitle = new SKFont(BoldFace, 13);
        using var fMono = new SKFont(MonoFace, 8.2f);
        using var fMonoBold = new SKFont(MonoBoldFace, 8.5f);
        using var fTotalBig = new SKFont(BoldFace, 10.5f);
        using var fThank = new SKFont(RegularFace, 18);

        var colIdxW = 24f;
        var colQtyW = 54f;
        var colPriceW = 76f;
        var colTotalW = 78f;
        var colDescW = contentW - colIdxW - colQtyW - colPriceW - colTotalW;

        var x0 = A4Margin;
        var xDesc = x0 + colIdxW;
        var xQty = xDesc + colDescW;
        var xPrice = xQty + colQtyW;
        var xTotal = xPrice + colPriceW;
        var xRight = A4Width - A4Margin;

        SKCanvas? canvas = null;
        float y = 0f;
        int pageNum = 0;

        void DrawTableHeader()
        {
            DrawLine(canvas!, x0, y, xRight, y, InkBlack, 1.5f);
            y += 14f;
            DrawText(canvas!, "#", x0 + 4, y, fSmallBold, InkBlack);
            DrawText(canvas!, "DESCRIPTION", xDesc + 4, y, fSmallBold, InkBlack);
            DrawText(canvas!, "QTY", xQty + colQtyW / 2f, y, fSmallBold, InkBlack, SKTextAlign.Center);
            DrawText(canvas!, "UNIT PRICE", xPrice + colPriceW - 4, y, fSmallBold, InkBlack, SKTextAlign.Right);
            DrawText(canvas!, "TOTAL", xRight - 4, y, fSmallBold, InkBlack, SKTextAlign.Right);
            y += 7f;
            DrawLine(canvas!, x0, y, xRight, y, InkBlack, 1.5f);
            y += 4f;
        }

        void StartNewPage(bool continuation)
        {
            if (canvas is not null)
            {
                DrawText(canvas, $"Invoice #{bill.Id} · Page {pageNum}", xRight, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
                doc.EndPage();
            }

            pageNum++;
            canvas = doc.BeginPage(A4Width, A4Height);
            canvas.Clear(SKColors.White);
            y = A4Margin;

            if (bill.IsVoided && !continuation)
            {
                using var bgPaint = FillPaint(DangerBg);
                using var borderPaint = StrokePaint(DangerRed, 1.2f);
                borderPaint.PathEffect = SKPathEffect.CreateDash([4f, 3f], 0f);
                var rect = new SKRect(x0, y, xRight, y + 26f);
                canvas.DrawRect(rect, bgPaint);
                canvas.DrawRect(rect, borderPaint);
                DrawText(canvas, "*** VOIDED TRANSACTION ***", x0 + contentW / 2f, y + 17f, fBodyBold, DangerRed, SKTextAlign.Center);
                y += 36f;
            }

            if (!continuation)
            {
                // Header: Logo + Brand left, store contact details right
                var leftY = y + 18f;
                var textStartX = x0;
                if (LazyLogoImage.Value is { } logo)
                {
                    const float logoH = 32f;
                    var logoW = logo.Height > 0 ? logoH * (logo.Width / (float)logo.Height) : logoH;
                    canvas.DrawImage(logo, new SKRect(x0, y + 2f, x0 + Math.Min(logoW, 64f), y + 2f + logoH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    textStartX = x0 + Math.Min(logoW, 64f) + 8f;
                }
                DrawText(canvas, storeName.ToUpperInvariant(), textStartX, leftY, fStore, InkBlack);
                leftY += 13f;
                if (!string.IsNullOrWhiteSpace(profile?.StoreSubtitle))
                {
                    DrawText(canvas, profile.StoreSubtitle.Trim(), textStartX, leftY, fSmall, InkMuted);
                    leftY += 11f;
                }
                if (!string.IsNullOrWhiteSpace(profile?.StoreWebsite))
                {
                    DrawText(canvas, profile.StoreWebsite.Trim(), textStartX, leftY, fSmallBold, AccentSky);
                    leftY += 11f;
                }

                var rightY = y + 10f;
                DrawText(canvas, storeName, xRight, rightY, fBodyBold, InkBlack, SKTextAlign.Right);
                rightY += 11f;
                if (!string.IsNullOrWhiteSpace(profile?.StoreAddress))
                {
                    DrawText(canvas, profile.StoreAddress.Trim(), xRight, rightY, fSmall, InkMuted, SKTextAlign.Right);
                    rightY += 10f;
                }
                if (!string.IsNullOrWhiteSpace(profile?.StoreCity))
                {
                    DrawText(canvas, profile.StoreCity.Trim(), xRight, rightY, fSmall, InkMuted, SKTextAlign.Right);
                    rightY += 10f;
                }
                if (!string.IsNullOrWhiteSpace(profile?.StorePhone))
                {
                    DrawText(canvas, $"Phone: {profile.StorePhone.Trim()}", xRight, rightY, fSmallBold, InkDark, SKTextAlign.Right);
                    rightY += 10f;
                }
                if (!string.IsNullOrWhiteSpace(profile?.StoreEmail))
                {
                    DrawText(canvas, profile.StoreEmail.Trim(), xRight, rightY, fSmall, AccentSky, SKTextAlign.Right);
                    rightY += 10f;
                }

                y = Math.Max(leftY, rightY) + 8f;

                // Accent divider
                DrawLine(canvas, x0, y, xRight, y, AccentSkyLight, 2f);
                y += 14f;

                // Meta: INVOICE TO left, INVOICE : Id right
                var metaTop = y;
                var metaLeftY = metaTop;
                var metaRightY = metaTop;

                var custName = string.IsNullOrWhiteSpace(bill.Customer) ? "Walk-in Customer" : bill.Customer.Trim();
                DrawText(canvas, "INVOICE TO:", x0 + 10f, metaLeftY + 9f, fSmallBold, InkLight);
                metaLeftY += 23f;
                DrawText(canvas, custName, x0 + 10f, metaLeftY, fCustTitle, InkBlack);
                metaLeftY += 13f;
                if (!string.IsNullOrWhiteSpace(bill.CustomerAddress))
                {
                    foreach (var line in WrapText(bill.CustomerAddress.Trim(), fSmall, contentW * 0.48f))
                    {
                        DrawText(canvas, line, x0 + 10f, metaLeftY, fSmall, InkMuted);
                        metaLeftY += 10f;
                    }
                }
                if (!string.IsNullOrWhiteSpace(bill.CustomerPhone))
                {
                    DrawText(canvas, bill.CustomerPhone.Trim(), x0 + 10f, metaLeftY, fSmallBold, InkDark);
                    metaLeftY += 10f;
                }
                DrawLine(canvas, x0, metaTop, x0, metaLeftY - 4f, AccentSky, 3.2f);

                DrawText(canvas, $"INVOICE : {bill.Id}", xRight, metaRightY + 14f, fInvTitle, AccentSky, SKTextAlign.Right);
                metaRightY += 27f;
                var localTime = ToStoreTime(bill.At, profile);
                DrawText(canvas, $"Date of Invoice: {localTime:dd/MM/yyyy}", xRight, metaRightY, fSmallBold, InkDark, SKTextAlign.Right);
                metaRightY += 11f;
                DrawText(canvas, $"Time: {localTime:hh:mm:ss tt} · Sold by: {bill.Cashier}", xRight, metaRightY, fSmall, InkMuted, SKTextAlign.Right);
                metaRightY += 11f;
                if (!string.IsNullOrWhiteSpace(bill.DeliveryCourier) || !string.IsNullOrWhiteSpace(bill.TrackingNumber))
                {
                    var courierParts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(bill.DeliveryCourier)) courierParts.Add($"Courier: {bill.DeliveryCourier}");
                    if (!string.IsNullOrWhiteSpace(bill.TrackingNumber)) courierParts.Add($"Tracking: {bill.TrackingNumber}");
                    DrawText(canvas, string.Join(" · ", courierParts), xRight, metaRightY, fSmallBold, InkDark, SKTextAlign.Right);
                    metaRightY += 11f;
                }

                y = Math.Max(metaLeftY, metaRightY) + 12f;
            }
            else
            {
                DrawText(canvas, $"{storeName} — INVOICE : {bill.Id} (continued)", x0, y + 10f, fSub, InkMuted);
                y += 18f;
            }

            DrawTableHeader();
        }

        StartNewPage(continuation: false);

        decimal totalQty = 0m;
        for (int i = 0; i < bill.Lines.Length; i++)
        {
            var line = bill.Lines[i];
            totalQty += line.Quantity;

            var nameText = line.Name;
            var wrappedName = WrapText(nameText, fBodyBold, colDescW - 10f);
            var hasWarranty = !string.IsNullOrWhiteSpace(line.Warranty);
            var rowH = Math.Max(18f, wrappedName.Count * 11f + (hasWarranty ? 13f : 0f) + 6f);

            if (y + rowH > A4Height - A4Margin - 28f)
            {
                StartNewPage(continuation: true);
            }

            if (i % 2 == 1)
            {
                using var zebra = FillPaint(ZebraBg);
                canvas!.DrawRect(x0, y - 2f, contentW, rowH, zebra);
            }

            var baseline = y + 11f;
            DrawText(canvas!, (i + 1).ToString(CultureInfo.InvariantCulture), x0 + 4, baseline, fBody, InkMuted);

            var descY = baseline;
            foreach (var part in wrappedName)
            {
                DrawText(canvas!, part, xDesc + 4, descY, fBodyBold, InkBlack);
                descY += 11f;
            }
            if (hasWarranty)
            {
                var badgeText = $"W: {line.Warranty!.Trim()}";
                var bw = fSmallBold.MeasureText(badgeText) + 8f;
                var bx = xDesc + 4;
                var by = descY - 7f;
                using var bpFill = FillPaint(AccentSkyBg);
                using var bpStroke = StrokePaint(AccentSkyBorder, 0.7f);
                var badgeRect = new SKRoundRect(new SKRect(bx, by, bx + bw, by + 11f), 2f, 2f);
                canvas!.DrawRoundRect(badgeRect, bpFill);
                canvas.DrawRoundRect(badgeRect, bpStroke);
                DrawText(canvas, badgeText, bx + 4f, by + 8f, fSmallBold, AccentSky);
            }

            DrawText(canvas!, line.Quantity.ToString("0.###", CultureInfo.InvariantCulture), xQty + colQtyW / 2f, baseline, fBody, InkDark, SKTextAlign.Center);
            DrawText(canvas!, FormatNum(line.UnitPrice), xPrice + colPriceW - 4, baseline, fMono, InkDark, SKTextAlign.Right);
            var lineTotalText = line.Total < 0 ? $"-{FormatNum(Math.Abs(line.Total))}" : FormatNum(line.Total);
            DrawText(canvas!, lineTotalText, xRight - 4, baseline, fMonoBold, InkBlack, SKTextAlign.Right);

            y += rowH;
            DrawLine(canvas!, x0, y - 2f, xRight, y - 2f, RuleLight, 0.6f);
        }

        // TOTAL QNTY row
        if (y + 28f > A4Height - A4Margin - 20f)
        {
            StartNewPage(continuation: true);
        }

        DrawLine(canvas!, x0, y - 1f, xRight, y - 1f, InkBlack, 1.4f);
        y += 14f;
        DrawText(canvas!, "TOTAL QNTY", xQty - 8f, y, fSmallBold, InkBlack, SKTextAlign.Right);
        DrawText(canvas!, totalQty.ToString("0.###", CultureInfo.InvariantCulture), xQty + colQtyW / 2f, y, fBodyBold, InkBlack, SKTextAlign.Center);
        DrawText(canvas!, FormatNum(bill.Subtotal), xRight - 4, y, fMonoBold, InkBlack, SKTextAlign.Right);
        y += 7f;
        DrawLine(canvas!, x0, y, xRight, y, InkBlack, 1.4f);
        y += 18f;

        // Estimate financial + closing block height
        var breakdownRows = 6 + (bill.DeliveryCharge > 0 ? 1 : 0) + (showBreakdown ? collectedPayments.Length : 0);
        var finHeight = breakdownRows * 15f + 56f;
        var closingHeight = 98f;
        if (y + finHeight + closingHeight > A4Height - A4Margin)
        {
            DrawText(canvas!, $"Invoice #{bill.Id} · Page {pageNum}", xRight, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
            doc.EndPage();
            pageNum++;
            canvas = doc.BeginPage(A4Width, A4Height);
            canvas.Clear(SKColors.White);
            y = A4Margin + 10f;
            DrawText(canvas, $"{storeName} — INVOICE : {bill.Id} (Summary)", x0, y, fSub, InkMuted);
            y += 18f;
        }

        // Financial breakdown (right aligned)
        var boxW = 240f;
        var bx0 = xRight - boxW;

        void DrawFinRow(string label, string value, SKColor? color = null, bool indent = false, bool drawBottomRule = true)
        {
            var c = color ?? InkDark;
            var fontLbl = indent ? fSmall : fSmallBold;
            var fontVal = indent ? fSmall : fMonoBold;
            DrawText(canvas!, label, bx0 + (indent ? 12f : 0f), y + 10f, fontLbl, indent ? InkLight : c);
            DrawText(canvas!, value, xRight - 2f, y + 10f, fontVal, indent ? InkLight : (color ?? InkBlack), SKTextAlign.Right);
            y += indent ? 12f : 15f;
            if (drawBottomRule)
            {
                DrawLine(canvas!, bx0, y - 1f, xRight, y - 1f, RuleLight, 0.7f);
            }
        }

        DrawFinRow("SUB TOTAL", FormatNum(bill.Subtotal), InkMuted);
        DrawFinRow("DISCOUNT", bill.Discount > 0 ? $"-{FormatNum(bill.Discount)}" : "0.00", bill.Discount > 0 ? DangerRed : InkLight);
        if (bill.DeliveryCharge > 0)
        {
            DrawFinRow("DELIVERY CHARGE", FormatNum(bill.DeliveryCharge), InkMuted);
        }
        DrawFinRow("INVOICE TOTAL", FormatNum(bill.Total), InkDark);
        DrawFinRow("PREVIOUS DUES", FormatNum(bill.PreviousDue), InkMuted);
        DrawFinRow("GRAND TOTAL", FormatNum(bill.Total + bill.PreviousDue), InkBlack);
        DrawFinRow("PAYMENT", FormatNum(collectedPaid), InkMuted, drawBottomRule: !(showBreakdown && collectedPayments.Length > 0));

        if (showBreakdown && collectedPayments.Length > 0)
        {
            for (int i = 0; i < collectedPayments.Length; i++)
            {
                var p = collectedPayments[i];
                var isLast = i == collectedPayments.Length - 1;
                DrawFinRow($"↳ {PaymentMethods.DisplayName(p.Method)}", FormatNum(p.Amount), InkLight, indent: true, drawBottomRule: isLast);
            }
        }

        y += 5f;
        DrawLine(canvas!, bx0, y, xRight, y, InkBlack, 1.5f);
        y += 16f;

        if (codAmount > 0)
        {
            DrawText(canvas!, "CASH ON DELIVERY, COLLECT", bx0, y, fTotalBig, AmberWarn);
            DrawText(canvas!, $"{FormatNum(codAmount)} {currency}", xRight, y, fTotalBig, AmberWarn, SKTextAlign.Right);
            y += 15f;
            if (presentDue > 0)
            {
                DrawText(canvas!, "PRESENT DUES", bx0, y, fBodyBold, SuccessGreen);
                DrawText(canvas!, $"{FormatNum(presentDue)} {currency}", xRight, y, fBodyBold, SuccessGreen, SKTextAlign.Right);
                y += 14f;
            }
        }
        else if (presentDue > 0)
        {
            DrawText(canvas!, "PRESENT DUES", bx0, y, fTotalBig, SuccessGreen);
            DrawText(canvas!, $"{FormatNum(presentDue)} {currency}", xRight, y, fTotalBig, SuccessGreen, SKTextAlign.Right);
            y += 15f;
        }
        else if (bill.Tendered > bill.Paid)
        {
            DrawText(canvas!, "CHANGE DUE", bx0, y, fTotalBig, SuccessGreen);
            DrawText(canvas!, $"{FormatNum(bill.Tendered - bill.Paid)} {currency}", xRight, y, fTotalBig, SuccessGreen, SKTextAlign.Right);
            y += 15f;
        }
        else
        {
            DrawText(canvas!, "PAID IN FULL", bx0, y, fTotalBig, SuccessGreen);
            DrawText(canvas!, $"0.00 {currency}", xRight, y, fTotalBig, SuccessGreen, SKTextAlign.Right);
            y += 15f;
        }

        // Closing section: Thank you, notes, footer, and signature lines (guard against footer overflow)
        if (y + 26f + 78f > A4Height - A4Margin)
        {
            DrawText(canvas!, $"Invoice #{bill.Id} · Page {pageNum}", xRight, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
            doc.EndPage();
            pageNum++;
            canvas = doc.BeginPage(A4Width, A4Height);
            canvas.Clear(SKColors.White);
            y = A4Margin;
        }

        var closingY = Math.Max(y + 26f, A4Height - A4Margin - 90f);
        DrawLine(canvas!, x0, closingY, xRight, closingY, RuleLight, 0.8f);
        closingY += 26f;

        DrawText(canvas!, "Thank you!", x0, closingY, fThank, InkDark);
        var noteY = closingY + 14f;
        if (!string.IsNullOrWhiteSpace(bill.Notes))
        {
            foreach (var nLine in WrapText(bill.Notes.Trim(), fSmall, 250f))
            {
                DrawText(canvas!, nLine, x0, noteY, fSmall, InkMuted);
                noteY += 10f;
            }
            noteY += 4f;
        }
        foreach (var fLine in WrapText(footer, fSmall, 260f))
        {
            DrawText(canvas!, fLine, x0, noteY, fSmall, InkLight);
            noteY += 9.5f;
        }

        var sigY = closingY + 36f;
        var sigW = 115f;
        var sig2X = xRight - sigW;
        var sig1X = sig2X - 24f - sigW;
        DrawLine(canvas!, sig1X, sigY, sig1X + sigW, sigY, RuleMed, 0.9f);
        DrawText(canvas!, "CUSTOMER SIGNATURE", sig1X + sigW / 2f, sigY + 11f, fSmallBold, InkLight, SKTextAlign.Center);

        DrawLine(canvas!, sig2X, sigY, sig2X + sigW, sigY, RuleMed, 0.9f);
        DrawText(canvas!, "AUTHORIZED SEAL & SIGNATURE", sig2X + sigW / 2f, sigY + 11f, fSmallBold, InkLight, SKTextAlign.Center);

        if (pageNum > 1)
        {
            DrawText(canvas!, $"Invoice #{bill.Id} · Page {pageNum}", xRight, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
        }

        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 2. SALE BILL — 80MM THERMAL RECEIPT (dynamic height + Code128B barcode)
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderSaleBillThermal80mm(
        SaleBill bill,
        AppCustomizationSettings? profile,
        AppBrandConfig brand,
        string currency)
    {
        var storeName = ResolveStoreName(profile, brand);
        var showBreakdown = profile?.ShowPaymentBreakdownOnBill ?? true;
        var footer = !string.IsNullOrWhiteSpace(profile?.InvoiceFooter)
            ? profile.InvoiceFooter.Trim()
            : "Thank you for shopping with us!";

        var contentW = ThermalWidth - ThermalMargin * 2;
        using var fTitle = new SKFont(BoldFace, 12);
        using var fSub = new SKFont(BoldFace, 8.2f);
        using var fBody = new SKFont(RegularFace, 7.6f);
        using var fBodyBold = new SKFont(BoldFace, 7.6f);
        using var fSmall = new SKFont(RegularFace, 6.8f);
        using var fMono = new SKFont(MonoFace, 7.5f);
        using var fMonoBold = new SKFont(MonoBoldFace, 7.8f);
        using var fTotal = new SKFont(BoldFace, 9.2f);

        var collectedPayments = bill.Payments
            .Where(p => p.Method != PaymentMethod.CashOnDelivery)
            .GroupBy(p => p.Method)
            .Select(g => (Method: g.Key, Amount: g.Sum(x => x.Amount)))
            .Where(g => g.Amount != 0)
            .ToArray();
        var collectedPaid = collectedPayments.Sum(p => p.Amount);
        var codAmount = bill.IsPendingDelivery
            ? bill.PendingCodAmount
            : bill.Payments.Where(p => p.Method == PaymentMethod.CashOnDelivery).Sum(p => p.Amount);
        var presentDue = bill.IsPendingDelivery
            ? Math.Max(0m, bill.Total + bill.PreviousDue - collectedPaid - codAmount)
            : (bill.IsDeliveryReturned || bill.IsVoided)
                ? bill.PreviousDue
                : bill.Total + bill.PreviousDue - bill.Paid;

        // Pre-wrap lines to compute exact dynamic receipt height
        var wrappedLines = bill.Lines.Select(line =>
        {
            var label = string.IsNullOrWhiteSpace(line.Warranty) ? line.Name : $"{line.Name} [W: {line.Warranty}]";
            return (Line: line, Parts: WrapText(label, fBodyBold, contentW - 74f));
        }).ToList();

        var addressLines = string.IsNullOrWhiteSpace(profile?.StoreAddress) ? [] : WrapText(profile.StoreAddress.Trim(), fSmall, contentW);
        var cityLines = string.IsNullOrWhiteSpace(profile?.StoreCity) ? [] : WrapText(profile.StoreCity.Trim(), fSmall, contentW);
        var footerLines = WrapText(footer, fSmall, contentW);
        var noteLines = string.IsNullOrWhiteSpace(bill.Notes) ? [] : WrapText($"Note: {bill.Notes.Trim()}", fSmall, contentW);

        float estH = ThermalMargin + 22f;
        if (bill.IsVoided) estH += 24f;
        estH += addressLines.Count * 9f + cityLines.Count * 9f;
        if (!string.IsNullOrWhiteSpace(profile?.StorePhone)) estH += 9f;
        if (!string.IsNullOrWhiteSpace(profile?.StoreEmail)) estH += 9f;
        if (!string.IsNullOrWhiteSpace(profile?.StoreWebsite)) estH += 9f;
        estH += 56f; // Mini Invoice + cashier + date
        if (!string.IsNullOrWhiteSpace(bill.DeliveryCourier)) estH += 9f;
        if (!string.IsNullOrWhiteSpace(bill.TrackingNumber)) estH += 9f;
        if (!string.IsNullOrWhiteSpace(bill.Customer)) estH += 10f;
        estH += 22f; // Table header
        foreach (var w in wrappedLines)
        {
            estH += Math.Max(14f, w.Parts.Count * 9.5f + 5f);
        }
        estH += 95f; // Totals block
        if (bill.DeliveryCharge > 0) estH += 11f;
        if (bill.PreviousDue > 0) estH += 11f;
        if (showBreakdown) estH += collectedPayments.Length * 10f;
        if (codAmount > 0) estH += 13f;
        if (presentDue > 0 || bill.Tendered > bill.Paid) estH += 13f;
        estH += noteLines.Count * 9f + footerLines.Count * 9f;
        estH += 62f + (LazyLogoImage.Value is not null ? 30f : 0f); // Logo + Barcode + POS {Id} + bottom pad

        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);
        var canvas = doc.BeginPage(ThermalWidth, estH);
        canvas.Clear(SKColors.White);

        var cx = ThermalWidth / 2f;
        var x0 = ThermalMargin;
        var xR = ThermalWidth - ThermalMargin;
        var y = ThermalMargin + 2f;

        if (bill.IsVoided)
        {
            using var bg = FillPaint(DangerBg);
            using var st = StrokePaint(DangerRed, 1f);
            st.PathEffect = SKPathEffect.CreateDash([3f, 2f], 0f);
            canvas.DrawRect(x0, y, contentW, 18f, bg);
            canvas.DrawRect(x0, y, contentW, 18f, st);
            DrawText(canvas, "*** VOIDED ***", cx, y + 12f, fSub, DangerRed, SKTextAlign.Center);
            y += 23f;
        }

        if (LazyLogoImage.Value is { } thermalLogo)
        {
            const float logoH = 24f;
            var logoW = Math.Min(48f, thermalLogo.Height > 0 ? logoH * (thermalLogo.Width / (float)thermalLogo.Height) : logoH);
            canvas.DrawImage(thermalLogo, new SKRect(cx - logoW / 2f, y, cx + logoW / 2f, y + logoH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            y += logoH + 4f;
        }

        DrawText(canvas, storeName.ToUpperInvariant(), cx, y + 11f, fTitle, InkBlack, SKTextAlign.Center);
        y += 16f;
        foreach (var l in addressLines) { DrawText(canvas, l, cx, y + 6f, fSmall, InkMuted, SKTextAlign.Center); y += 9f; }
        foreach (var l in cityLines) { DrawText(canvas, l, cx, y + 6f, fSmall, InkMuted, SKTextAlign.Center); y += 9f; }
        if (!string.IsNullOrWhiteSpace(profile?.StorePhone)) { DrawText(canvas, $"Phone: {profile.StorePhone.Trim()}", cx, y + 6f, fSmall, InkDark, SKTextAlign.Center); y += 9f; }
        if (!string.IsNullOrWhiteSpace(profile?.StoreEmail)) { DrawText(canvas, profile.StoreEmail.Trim(), cx, y + 6f, fSmall, InkLight, SKTextAlign.Center); y += 9f; }
        if (!string.IsNullOrWhiteSpace(profile?.StoreWebsite)) { DrawText(canvas, profile.StoreWebsite.Trim(), cx, y + 6f, fSmall, InkLight, SKTextAlign.Center); y += 9f; }

        y += 5f;
        DrawText(canvas, "MINI INVOICE", cx, y + 7f, fSub, InkBlack, SKTextAlign.Center);
        y += 11f;
        DrawDashedLine(canvas, x0, y, xR, y, RuleMed, 0.8f);
        y += 10f;

        DrawText(canvas, $"Sold by: {bill.Cashier}", cx, y, fSmall, InkDark, SKTextAlign.Center);
        y += 9f;
        DrawText(canvas, ToStoreTime(bill.At, profile).ToString("dd.MM.yyyy hh:mm:ss tt", CultureInfo.InvariantCulture), cx, y, fSmall, InkMuted, SKTextAlign.Center);
        y += 9f;
        if (!string.IsNullOrWhiteSpace(bill.Customer))
        {
            DrawText(canvas, $"Customer: {bill.Customer}", cx, y, fSmall, InkDark, SKTextAlign.Center);
            y += 9f;
        }
        if (!string.IsNullOrWhiteSpace(bill.DeliveryCourier))
        {
            DrawText(canvas, $"Courier: {bill.DeliveryCourier}", cx, y, fSmall, InkDark, SKTextAlign.Center);
            y += 9f;
        }
        if (!string.IsNullOrWhiteSpace(bill.TrackingNumber))
        {
            DrawText(canvas, $"Tracking: {bill.TrackingNumber}", cx, y, fSmall, InkDark, SKTextAlign.Center);
            y += 9f;
        }

        y += 4f;
        DrawLine(canvas, x0, y, xR, y, InkBlack, 1f);
        y += 10f;
        DrawText(canvas, "Item", x0, y, fBodyBold, InkBlack);
        DrawText(canvas, "Qty", xR - 48f, y, fBodyBold, InkBlack, SKTextAlign.Center);
        DrawText(canvas, "Total", xR, y, fBodyBold, InkBlack, SKTextAlign.Right);
        y += 4f;
        DrawLine(canvas, x0, y, xR, y, InkBlack, 1f);
        y += 9f;

        foreach (var (line, parts) in wrappedLines)
        {
            var topY = y;
            for (int p = 0; p < parts.Count; p++)
            {
                DrawText(canvas, parts[p], x0, y, fBodyBold, InkBlack);
                y += 9.5f;
            }
            DrawText(canvas, line.Quantity.ToString("0.###", CultureInfo.InvariantCulture), xR - 48f, topY, fBody, InkDark, SKTextAlign.Center);
            var tStr = line.Total < 0 ? $"-{FormatNum(Math.Abs(line.Total))}" : FormatNum(line.Total);
            DrawText(canvas, tStr, xR, topY, fMono, InkBlack, SKTextAlign.Right);
            y += 3f;
            DrawLine(canvas, x0, y - 2f, xR, y - 2f, RuleLight, 0.5f);
            y += 2f;
        }

        DrawLine(canvas, x0, y, xR, y, InkBlack, 1f);
        y += 10f;

        void DrawTRow(string label, string val, SKFont? lf = null, SKFont? vf = null, SKColor? color = null, bool indent = false)
        {
            var c = color ?? InkDark;
            DrawText(canvas, label, x0 + (indent ? 8f : 0f), y, lf ?? fBody, c);
            DrawText(canvas, val, xR, y, vf ?? fMono, c, SKTextAlign.Right);
            y += indent ? 10f : 11.5f;
        }

        DrawTRow("Sub Total", FormatNum(bill.Subtotal));
        DrawTRow("Discount", bill.Discount > 0 ? $"-{FormatNum(bill.Discount)}" : "0.00", color: bill.Discount > 0 ? DangerRed : InkMuted);
        if (bill.DeliveryCharge > 0) DrawTRow("Delivery Charge", FormatNum(bill.DeliveryCharge));
        DrawDashedLine(canvas, x0, y - 6f, xR, y - 6f, RuleMed, 0.5f);
        DrawTRow("Invoice Total", FormatNum(bill.Total), fTotal, fMonoBold, InkBlack);
        if (bill.PreviousDue > 0) DrawTRow("Previous Dues", FormatNum(bill.PreviousDue));
        if (collectedPaid != 0)
        {
            DrawTRow("Paid", FormatNum(collectedPaid));
            if (showBreakdown && collectedPayments.Length > 0)
            {
                foreach (var p in collectedPayments)
                {
                    DrawTRow($"↳ {PaymentMethods.DisplayName(p.Method)}", FormatNum(p.Amount), fSmall, fSmall, InkLight, indent: true);
                }
            }
        }
        if (codAmount > 0)
        {
            DrawDashedLine(canvas, x0, y - 6f, xR, y - 6f, RuleMed, 0.5f);
            DrawTRow("COD, Collect", FormatNum(codAmount), fBodyBold, fMonoBold, AmberWarn);
        }
        if (presentDue > 0)
        {
            DrawTRow("Present Dues", $"{FormatNum(presentDue)} {currency}", fBodyBold, fMonoBold, SuccessGreen);
        }
        else if (bill.Tendered > bill.Paid)
        {
            DrawTRow("Change Due", $"{FormatNum(bill.Tendered - bill.Paid)} {currency}", fBodyBold, fMonoBold, InkBlack);
        }

        if (noteLines.Count > 0)
        {
            y += 3f;
            foreach (var l in noteLines) { DrawText(canvas, l, cx, y, fSmall, InkMuted, SKTextAlign.Center); y += 9f; }
        }

        y += 6f;
        foreach (var l in footerLines) { DrawText(canvas, l, cx, y, fSmall, InkLight, SKTextAlign.Center); y += 9f; }

        // Scannable Code 128B barcode for POS {Id}
        var barcodeText = $"POS {bill.Id}";
        y += 6f;
        DrawCode128B(canvas, barcodeText, x0 + 14f, y, contentW - 28f, 30f);
        y += 39f;
        DrawText(canvas, barcodeText, cx, y, fMonoBold, InkBlack, SKTextAlign.Center);

        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 3. PURCHASE RECEIPT — A4
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderPurchaseReceiptA4(
        PurchaseDetail detail,
        AppCustomizationSettings? profile,
        AppBrandConfig brand,
        string currency)
    {
        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        var r = detail.Receipt;
        var storeName = ResolveStoreName(profile, brand);
        var contentW = A4Width - A4Margin * 2;
        var x0 = A4Margin;
        var xR = A4Width - A4Margin;
        var due = r.Total - r.Paid;

        using var fStore = new SKFont(BoldFace, 18);
        using var fTitle = new SKFont(BoldFace, 15);
        using var fBody = new SKFont(RegularFace, 8.5f);
        using var fBodyBold = new SKFont(BoldFace, 8.5f);
        using var fSmall = new SKFont(RegularFace, 7.5f);
        using var fSmallBold = new SKFont(BoldFace, 7.5f);
        using var fMono = new SKFont(MonoFace, 8.2f);
        using var fMonoBold = new SKFont(MonoBoldFace, 8.5f);

        var colIdx = 26f;
        var colQty = 60f;
        var colCost = 82f;
        var colTot = 88f;
        var colName = contentW - colIdx - colQty - colCost - colTot;

        SKCanvas? canvas = null;
        float y = 0f;
        int page = 0;

        void DrawHeaderRow()
        {
            DrawLine(canvas!, x0, y, xR, y, InkBlack, 1.4f);
            y += 14f;
            DrawText(canvas!, "#", x0 + 4, y, fSmallBold, InkBlack);
            DrawText(canvas!, "ITEM DESCRIPTION", x0 + colIdx + 4, y, fSmallBold, InkBlack);
            DrawText(canvas!, "QTY", x0 + colIdx + colName + colQty / 2f, y, fSmallBold, InkBlack, SKTextAlign.Center);
            DrawText(canvas!, "UNIT COST", xR - colTot - 6f, y, fSmallBold, InkBlack, SKTextAlign.Right);
            DrawText(canvas!, "LINE TOTAL", xR - 4f, y, fSmallBold, InkBlack, SKTextAlign.Right);
            y += 7f;
            DrawLine(canvas!, x0, y, xR, y, InkBlack, 1.4f);
            y += 5f;
        }

        void StartPage(bool cont)
        {
            if (canvas is not null)
            {
                DrawText(canvas, $"Purchase #{r.Number} · Page {page}", xR, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
                doc.EndPage();
            }
            page++;
            canvas = doc.BeginPage(A4Width, A4Height);
            canvas.Clear(SKColors.White);
            y = A4Margin;

            if (!cont)
            {
                DrawText(canvas, storeName.ToUpperInvariant(), x0, y + 16f, fStore, InkBlack);
                DrawText(canvas, r.Total < 0 ? "PURCHASE RETURN" : "PURCHASE RECEIPT", xR, y + 16f, fTitle, AccentSky, SKTextAlign.Right);
                y += 28f;
                if (!string.IsNullOrWhiteSpace(profile?.StoreAddress))
                {
                    DrawText(canvas, profile.StoreAddress.Trim(), x0, y, fSmall, InkMuted);
                }
                DrawText(canvas, $"Receipt #: {r.Number}", xR, y, fBodyBold, InkDark, SKTextAlign.Right);
                y += 11f;
                if (!string.IsNullOrWhiteSpace(profile?.StorePhone))
                {
                    DrawText(canvas, $"Phone: {profile.StorePhone.Trim()}", x0, y, fSmall, InkMuted);
                }
                DrawText(canvas, $"Date: {ToStoreTime(r.At, profile):dd/MM/yyyy hh:mm tt}", xR, y, fSmall, InkMuted, SKTextAlign.Right);
                y += 12f;
                DrawLine(canvas, x0, y, xR, y, AccentSkyLight, 1.8f);
                y += 16f;

                DrawText(canvas, "SUPPLIER", x0, y, fSmallBold, InkLight);
                DrawText(canvas, "RECEIVING LOCATION", x0 + contentW * 0.55f, y, fSmallBold, InkLight);
                y += 14f;
                DrawText(canvas, r.Party, x0, y, fBodyBold, InkBlack);
                DrawText(canvas, detail.Location, x0 + contentW * 0.55f, y, fBodyBold, InkBlack);
                y += 12f;
                if (!string.IsNullOrWhiteSpace(detail.Invoice))
                {
                    DrawText(canvas, $"Supplier Invoice: {detail.Invoice}", x0, y, fSmall, InkMuted);
                    y += 12f;
                }
                y += 6f;
            }
            else
            {
                DrawText(canvas, $"{storeName} — Purchase Receipt {r.Number} (continued)", x0, y + 10f, fBodyBold, InkMuted);
                y += 18f;
            }

            DrawHeaderRow();
        }

        StartPage(false);

        for (int i = 0; i < detail.Lines.Length; i++)
        {
            var line = detail.Lines[i];
            var nameParts = WrapText(line.Name, fBodyBold, colName - 8f);
            var rowH = Math.Max(18f, nameParts.Count * 11f + 8f);
            if (y + rowH > A4Height - A4Margin - 24f)
            {
                StartPage(true);
            }
            if (i % 2 == 1)
            {
                using var zebra = FillPaint(ZebraBg);
                canvas!.DrawRect(x0, y - 2f, contentW, rowH, zebra);
            }

            var baseline = y + 11f;
            DrawText(canvas!, (i + 1).ToString(CultureInfo.InvariantCulture), x0 + 4, baseline, fBody, InkMuted);
            var dy = baseline;
            foreach (var part in nameParts)
            {
                DrawText(canvas!, part, x0 + colIdx + 4, dy, fBodyBold, InkBlack);
                dy += 11f;
            }
            DrawText(canvas!, $"{line.Quantity:0.###} {line.Unit}", x0 + colIdx + colName + colQty / 2f, baseline, fSmall, InkDark, SKTextAlign.Center);
            DrawText(canvas!, FormatNum(line.Cost), xR - colTot - 6f, baseline, fMono, InkDark, SKTextAlign.Right);
            DrawText(canvas!, FormatNum(line.Total), xR - 4f, baseline, fMonoBold, line.Total < 0 ? AmberWarn : InkBlack, SKTextAlign.Right);
            y += rowH;
            DrawLine(canvas!, x0, y - 2f, xR, y - 2f, RuleLight, 0.6f);
        }

        y += 14f;
        if (y + 90f > A4Height - A4Margin)
        {
            StartPage(true);
        }

        var bx = xR - 220f;
        void SumRow(string lbl, string val, SKColor? color = null)
        {
            DrawText(canvas!, lbl, bx, y + 10f, fSmallBold, color ?? InkMuted);
            DrawText(canvas!, $"{val} {currency}", xR, y + 10f, fMonoBold, color ?? InkBlack, SKTextAlign.Right);
            y += 16f;
            DrawLine(canvas!, bx, y - 1f, xR, y - 1f, RuleLight, 0.7f);
        }

        SumRow("TOTAL", FormatNum(r.Total), InkBlack);
        SumRow("PAID", FormatNum(r.Paid), SuccessGreen);
        SumRow("BALANCE DUE", FormatNum(due), due > 0 ? AmberWarn : SuccessGreen);

        if (!string.IsNullOrWhiteSpace(detail.Notes))
        {
            y += 12f;
            DrawText(canvas!, $"Notes: {detail.Notes}", x0, y, fSmall, InkMuted);
        }

        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 4. THERMAL BARCODE LABELS ROLL PDF (e.g. 57x25, 50x30, 50x25, 40x30, 60x40 mm)
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderBarcodeLabelsPdf(
        IReadOnlyList<(BarcodeLabel Label, decimal? Price, int Copies)> items,
        int widthMm,
        int heightMm,
        string storeName,
        string currency)
    {
        var pageW = Math.Max(20, widthMm) * MmToPt;
        var pageH = Math.Max(15, heightMm) * MmToPt;
        var padX = 5f;
        var padY = 4f;
        var innerW = pageW - padX * 2;
        var cx = pageW / 2f;

        using var fStore = new SKFont(BoldFace, Math.Clamp(pageH * 0.085f, 5.2f, 7.2f));
        using var fName = new SKFont(BoldFace, Math.Clamp(pageH * 0.11f, 6.2f, 8.8f));
        using var fCode = new SKFont(MonoBoldFace, Math.Clamp(pageH * 0.095f, 5.8f, 7.6f));
        using var fPrice = new SKFont(BoldFace, Math.Clamp(pageH * 0.125f, 6.8f, 9.8f));

        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        var safeStore = string.IsNullOrWhiteSpace(storeName) ? "RetailPOS" : storeName.Trim().ToUpperInvariant();
        var renderedAny = false;

        foreach (var (label, price, rawCopies) in items)
        {
            if (string.IsNullOrWhiteSpace(label.Barcode)) continue;
            var copies = Math.Clamp(rawCopies, 1, 100);
            for (int c = 0; c < copies; c++)
            {
                renderedAny = true;
                var canvas = doc.BeginPage(pageW, pageH);
                canvas.Clear(SKColors.White);

                var y = padY;
                DrawText(canvas, TruncateToWidth(safeStore, fStore, innerW), cx, y + fStore.Size, fStore, InkMuted, SKTextAlign.Center);
                y += fStore.Size + 2.5f;

                DrawText(canvas, TruncateToWidth(label.Name, fName, innerW), cx, y + fName.Size, fName, InkBlack, SKTextAlign.Center);
                y += fName.Size + 3.5f;

                var footerH = fCode.Size + 3f + (price.HasValue ? fPrice.Size + 2.5f : 0f);
                var barH = Math.Max(14f, pageH - y - footerH - padY);
                DrawCode128B(canvas, label.Barcode.Trim(), padX + 2f, y, innerW - 4f, barH);
                y += barH + fCode.Size + 1.5f;

                DrawText(canvas, label.Barcode.Trim(), cx, y, fCode, InkBlack, SKTextAlign.Center);
                if (price.HasValue)
                {
                    y += fPrice.Size + 1.5f;
                    DrawText(canvas, $"{FormatNum(price.Value)} {currency}", cx, y, fPrice, AccentSky, SKTextAlign.Center);
                }

                doc.EndPage();
            }
        }

        if (!renderedAny)
        {
            var canvas = doc.BeginPage(pageW, pageH);
            canvas.Clear(SKColors.White);
            DrawText(canvas, "No printable barcodes", cx, pageH / 2f, fName, InkMuted, SKTextAlign.Center);
            doc.EndPage();
        }

        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 5. PARTY LEDGER STATEMENT — A4
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderPartyLedgerA4(
        PartyLedgerReport ledger,
        AppCustomizationSettings? profile,
        AppBrandConfig brand,
        string currency)
    {
        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        var storeName = ResolveStoreName(profile, brand);
        var contentW = A4Width - A4Margin * 2;
        var x0 = A4Margin;
        var xR = A4Width - A4Margin;

        using var fStore = new SKFont(BoldFace, 16);
        using var fTitle = new SKFont(BoldFace, 13);
        using var fBody = new SKFont(RegularFace, 7.6f);
        using var fBodyBold = new SKFont(BoldFace, 7.6f);
        using var fSmall = new SKFont(RegularFace, 7f);
        using var fSmallBold = new SKFont(BoldFace, 7f);
        using var fMono = new SKFont(MonoFace, 7.3f);
        using var fMonoBold = new SKFont(MonoBoldFace, 7.4f);

        var colDate = 68f;
        var colRef = 62f;
        var colDr = 68f;
        var colCr = 68f;
        var colBal = 74f;
        var colSubj = contentW - colDate - colRef - colDr - colCr - colBal;

        SKCanvas? canvas = null;
        float y = 0f;
        int page = 0;

        void DrawTableHeader()
        {
            DrawLine(canvas!, x0, y, xR, y, InkBlack, 1.2f);
            y += 13f;
            DrawText(canvas!, "DATE", x0 + 3, y, fSmallBold, InkBlack);
            DrawText(canvas!, "DESCRIPTION", x0 + colDate + 3, y, fSmallBold, InkBlack);
            DrawText(canvas!, "REF", x0 + colDate + colSubj + 3, y, fSmallBold, InkBlack);
            DrawText(canvas!, "DEBIT", xR - colCr - colBal - 4, y, fSmallBold, InkBlack, SKTextAlign.Right);
            DrawText(canvas!, "CREDIT", xR - colBal - 4, y, fSmallBold, InkBlack, SKTextAlign.Right);
            DrawText(canvas!, "BALANCE", xR - 3, y, fSmallBold, InkBlack, SKTextAlign.Right);
            y += 6f;
            DrawLine(canvas!, x0, y, xR, y, InkBlack, 1.2f);
            y += 4f;
        }

        void StartPage(bool cont)
        {
            if (canvas is not null)
            {
                DrawText(canvas, $"Ledger · {ledger.PartyName} · Page {page}", xR, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
                doc.EndPage();
            }
            page++;
            canvas = doc.BeginPage(A4Width, A4Height);
            canvas.Clear(SKColors.White);
            y = A4Margin;

            if (!cont)
            {
                DrawText(canvas, storeName.ToUpperInvariant(), x0, y + 14f, fStore, InkBlack);
                DrawText(canvas, ledger.IsSupplier ? "SUPPLIER LEDGER STATEMENT" : "CUSTOMER LEDGER STATEMENT", xR, y + 14f, fTitle, AccentSky, SKTextAlign.Right);
                y += 26f;
                DrawLine(canvas, x0, y, xR, y, AccentSkyLight, 1.6f);
                y += 14f;

                DrawText(canvas, ledger.PartyName, x0, y + 2f, fBodyBold, InkBlack);
                DrawText(canvas, $"Period: {ledger.Start:yyyy-MM-dd} to {ledger.End:yyyy-MM-dd} ({ledger.Period})", xR, y + 2f, fSmall, InkMuted, SKTextAlign.Right);
                y += 12f;
                var contact = string.Join(" · ", new[] { ledger.Phone, ledger.Address }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(contact))
                {
                    DrawText(canvas, contact, x0, y, fSmall, InkMuted);
                    y += 11f;
                }
                if (ledger.IncludeVoided)
                {
                    DrawText(canvas, $"Includes {ledger.VoidedCount} voided transaction(s)", xR, y - 11f, fSmallBold, AmberWarn, SKTextAlign.Right);
                }

                // Summary strip
                y += 4f;
                var boxW = (contentW - 18f) / 4f;
                (string Label, string Value, SKColor Color)[] kpis =
                [
                    ("OPENING", $"{FormatNum(ledger.OpeningBalance)} {currency}", InkDark),
                    ("TOTAL DEBIT", $"{FormatNum(ledger.TotalDebit)} {currency}", InkBlack),
                    ("TOTAL CREDIT", $"{FormatNum(ledger.TotalCredit)} {currency}", SuccessGreen),
                    ("CLOSING", $"{FormatNum(ledger.ClosingBalance)} {currency}", ledger.ClosingBalance > 0 ? AmberWarn : SuccessGreen)
                ];
                for (int k = 0; k < kpis.Length; k++)
                {
                    var kx = x0 + k * (boxW + 6f);
                    using var bg = FillPaint(ZebraBg);
                    using var st = StrokePaint(RuleLight, 0.8f);
                    canvas.DrawRoundRect(new SKRoundRect(new SKRect(kx, y, kx + boxW, y + 32f), 4f, 4f), bg);
                    canvas.DrawRoundRect(new SKRoundRect(new SKRect(kx, y, kx + boxW, y + 32f), 4f, 4f), st);
                    DrawText(canvas, kpis[k].Label, kx + 8f, y + 11f, fSmallBold, InkLight);
                    DrawText(canvas, kpis[k].Value, kx + 8f, y + 24f, fMonoBold, kpis[k].Color);
                }
                y += 44f;
            }
            else
            {
                DrawText(canvas, $"{ledger.PartyName} — Statement (continued)", x0, y + 10f, fBodyBold, InkMuted);
                y += 18f;
            }

            DrawTableHeader();
        }

        StartPage(false);

        for (int i = 0; i < ledger.Entries.Count; i++)
        {
            var e = ledger.Entries[i];
            var desc = string.IsNullOrWhiteSpace(e.Remarks) ? e.Subject : $"{e.Subject} — {e.Remarks}";
            if (e.IsVoided) desc = $"[VOID] {desc}";
            var parts = WrapText(desc, fBody, colSubj - 8f);
            var rowH = Math.Max(15f, parts.Count * 9.5f + 5f);

            if (y + rowH > A4Height - A4Margin - 22f)
            {
                StartPage(true);
            }

            if (e.IsVoided)
            {
                using var vbg = FillPaint(DangerBg);
                canvas!.DrawRect(x0, y - 1f, contentW, rowH, vbg);
            }
            else if (i % 2 == 1)
            {
                using var zbg = FillPaint(ZebraBg);
                canvas!.DrawRect(x0, y - 1f, contentW, rowH, zbg);
            }

            var textCol = e.IsVoided ? DangerRed : InkDark;
            var baseline = y + 9.5f;
            DrawText(canvas!, ToStoreTime(e.Date, profile).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x0 + 3, baseline, fMono, textCol);
            var dy = baseline;
            foreach (var p in parts)
            {
                DrawText(canvas!, p, x0 + colDate + 3, dy, e.IsVoided ? fSmall : fBody, textCol);
                dy += 9.5f;
            }
            DrawText(canvas!, e.Reference ?? "—", x0 + colDate + colSubj + 3, baseline, fMono, InkMuted);
            DrawText(canvas!, e.Debit is > 0 ? FormatNum(e.Debit.Value) : "—", xR - colCr - colBal - 4, baseline, fMono, textCol, SKTextAlign.Right);
            DrawText(canvas!, e.Credit is > 0 ? FormatNum(e.Credit.Value) : "—", xR - colBal - 4, baseline, fMono, e.IsVoided ? DangerRed : SuccessGreen, SKTextAlign.Right);
            DrawText(canvas!, FormatNum(e.Balance), xR - 3, baseline, fMonoBold, textCol, SKTextAlign.Right);

            y += rowH;
            DrawLine(canvas!, x0, y - 1f, xR, y - 1f, RuleLight, 0.5f);
        }

        DrawText(canvas!, $"Statement generated {DateTime.Now:yyyy-MM-dd HH:mm} · Page {page}", xR, A4Height - 18f, fSmall, InkLight, SKTextAlign.Right);
        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 6. GENERIC REPORT TABLE PDF — A4 Portrait or Landscape
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderReportTablePdf(
        ReportPrintDocument report,
        AppCustomizationSettings? profile = null,
        AppBrandConfig? brand = null)
    {
        var pageW = report.Landscape ? A4Height : A4Width;
        var pageH = report.Landscape ? A4Width : A4Height;
        const float margin = 30f;
        var contentW = pageW - margin * 2f;
        var x0 = margin;
        var xR = pageW - margin;

        var storeName = brand is not null
            ? ResolveStoreName(profile, brand)
            : (!string.IsNullOrWhiteSpace(profile?.StoreName) ? profile.StoreName.Trim() : "RetailPOS");

        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        using var fStore = new SKFont(BoldFace, 14f);
        using var fTitle = new SKFont(BoldFace, 12.5f);
        using var fSub = new SKFont(RegularFace, 7.6f);
        using var fKpiLbl = new SKFont(BoldFace, 6.4f);
        using var fKpiVal = new SKFont(BoldFace, 9.6f);
        using var fHdr = new SKFont(BoldFace, 6.8f);
        using var fCell = new SKFont(RegularFace, 6.9f);
        using var fCellBold = new SKFont(BoldFace, 6.9f);
        using var fFoot = new SKFont(RegularFace, 6.5f);

        var colCount = Math.Max(1, report.Headers.Count);
        var weights = new float[colCount];
        float totalWeight = 0f;
        for (int c = 0; c < colCount; c++)
        {
            var w = report.ColumnWeights is not null && c < report.ColumnWeights.Count && report.ColumnWeights[c] > 0f
                ? report.ColumnWeights[c]
                : (c == 0 ? 1.8f : 1f);
            weights[c] = w;
            totalWeight += w;
        }
        var colWidths = new float[colCount];
        var colStarts = new float[colCount];
        var cx = x0;
        for (int c = 0; c < colCount; c++)
        {
            colStarts[c] = cx;
            colWidths[c] = contentW * (weights[c] / totalWeight);
            cx += colWidths[c];
        }

        bool IsRight(int c) => report.RightAlign is not null && c < report.RightAlign.Count && report.RightAlign[c];

        var generatedStamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        SKCanvas? canvas = null;
        float y = 0f;
        int page = 0;

        void DrawTableHeader()
        {
            using var hdrBg = FillPaint(AccentSkyBg);
            canvas!.DrawRect(x0, y, contentW, 18f, hdrBg);
            DrawLine(canvas, x0, y, xR, y, InkBlack, 1.1f);
            DrawLine(canvas, x0, y + 18f, xR, y + 18f, InkBlack, 1.0f);
            for (int c = 0; c < colCount; c++)
            {
                var headerText = report.Headers.Count > c ? report.Headers[c].ToUpperInvariant() : string.Empty;
                var maxW = Math.Max(12f, colWidths[c] - 6f);
                var clipped = TruncateToWidth(headerText, fHdr, maxW);
                var tx = IsRight(c) ? colStarts[c] + colWidths[c] - 3f : colStarts[c] + 3f;
                var align = IsRight(c) ? SKTextAlign.Right : SKTextAlign.Left;
                DrawText(canvas, clipped, tx, y + 11.5f, fHdr, InkBlack, align);
            }
            y += 20f;
        }

        void StartPage(bool continuation)
        {
            if (canvas is not null)
            {
                DrawText(canvas, $"{report.Title} · Generated {generatedStamp} · Page {page}", xR, pageH - 14f, fFoot, InkLight, SKTextAlign.Right);
                doc.EndPage();
            }

            page++;
            canvas = doc.BeginPage(pageW, pageH);
            canvas.Clear(SKColors.White);
            y = margin;

            if (!continuation)
            {
                DrawText(canvas, storeName.ToUpperInvariant(), x0, y + 12f, fStore, InkBlack);
                DrawText(canvas, report.Title.ToUpperInvariant(), xR, y + 12f, fTitle, AccentSky, SKTextAlign.Right);
                y += 19f;
                if (!string.IsNullOrWhiteSpace(report.Subtitle))
                {
                    DrawText(canvas, TruncateToWidth(report.Subtitle, fSub, contentW * 0.65f), x0, y + 4f, fSub, InkMuted);
                }
                DrawText(canvas, $"Generated {generatedStamp}", xR, y + 4f, fSub, InkLight, SKTextAlign.Right);
                y += 10f;
                DrawLine(canvas, x0, y, xR, y, AccentSkyLight, 1.5f);
                y += 10f;

                if (!string.IsNullOrWhiteSpace(report.FilterStrip))
                {
                    using var pillBg = FillPaint(ZebraBg);
                    using var pillSt = StrokePaint(RuleLight, 0.7f);
                    var stripRect = new SKRoundRect(new SKRect(x0, y, xR, y + 16f), 3f, 3f);
                    canvas.DrawRoundRect(stripRect, pillBg);
                    canvas.DrawRoundRect(stripRect, pillSt);
                    DrawText(canvas, TruncateToWidth(report.FilterStrip, fFoot, contentW - 12f), x0 + 6f, y + 10.5f, fFoot, InkDark);
                    y += 22f;
                }

                if (report.Kpis.Count > 0)
                {
                    var kCount = Math.Min(report.Kpis.Count, 5);
                    var gap = 6f;
                    var boxW = (contentW - gap * (kCount - 1)) / kCount;
                    for (int k = 0; k < kCount; k++)
                    {
                        var kpi = report.Kpis[k];
                        var kx = x0 + k * (boxW + gap);
                        using var bg = FillPaint(ZebraBg);
                        using var st = StrokePaint(RuleLight, 0.75f);
                        var rr = new SKRoundRect(new SKRect(kx, y, kx + boxW, y + 34f), 4f, 4f);
                        canvas.DrawRoundRect(rr, bg);
                        canvas.DrawRoundRect(rr, st);
                        DrawText(canvas, TruncateToWidth(kpi.Label.ToUpperInvariant(), fKpiLbl, boxW - 10f), kx + 6f, y + 10f, fKpiLbl, InkLight);
                        DrawText(canvas, TruncateToWidth(kpi.Value, fKpiVal, boxW - 10f), kx + 6f, y + 23f, fKpiVal, InkBlack);
                        if (!string.IsNullOrWhiteSpace(kpi.Sub))
                        {
                            DrawText(canvas, TruncateToWidth(kpi.Sub, fFoot, boxW - 10f), kx + 6f, y + 31f, fFoot, InkMuted);
                        }
                    }
                    y += 42f;
                }
            }
            else
            {
                DrawText(canvas, $"{storeName} — {report.Title} (continued)", x0, y + 9f, fSub, InkMuted);
                y += 16f;
            }

            if (report.Headers.Count > 0)
            {
                DrawTableHeader();
            }
        }

        StartPage(false);

        if (report.Rows.Count == 0)
        {
            DrawText(canvas!, "No rows matched the current filters.", x0 + 4f, y + 14f, fSub, InkMuted);
        }
        else
        {
            for (int r = 0; r < report.Rows.Count; r++)
            {
                var row = report.Rows[r];
                var wrappedCols = new List<string>[colCount];
                int maxLines = 1;
                for (int c = 0; c < colCount; c++)
                {
                    var text = c < row.Count ? row[c] ?? string.Empty : string.Empty;
                    var maxW = Math.Max(10f, colWidths[c] - 6f);
                    var lines = WrapText(text, fCell, maxW);
                    if (lines.Count == 0) lines.Add(string.Empty);
                    wrappedCols[c] = lines;
                    if (lines.Count > maxLines) maxLines = lines.Count;
                }

                var rowH = Math.Max(13f, maxLines * 8.6f + 4.5f);
                if (y + rowH > pageH - margin - 18f)
                {
                    StartPage(true);
                }

                if (r % 2 == 1)
                {
                    using var zbg = FillPaint(ZebraBg);
                    canvas!.DrawRect(x0, y, contentW, rowH, zbg);
                }

                for (int c = 0; c < colCount; c++)
                {
                    var lines = wrappedCols[c];
                    var right = IsRight(c);
                    var tx = right ? colStarts[c] + colWidths[c] - 3f : colStarts[c] + 3f;
                    var align = right ? SKTextAlign.Right : SKTextAlign.Left;
                    var font = c == 0 ? fCellBold : fCell;
                    var ly = y + 9.2f;
                    for (int li = 0; li < lines.Count; li++)
                    {
                        DrawText(canvas!, lines[li], tx, ly, font, InkDark, align);
                        ly += 8.6f;
                    }
                }

                y += rowH;
                DrawLine(canvas!, x0, y, xR, y, RuleLight, 0.45f);
            }
        }

        DrawText(canvas!, $"{report.Title} · Generated {generatedStamp} · {report.Rows.Count} row(s) · Page {page}", xR, pageH - 14f, fFoot, InkLight, SKTextAlign.Right);
        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Pure C# Code 128B Barcode Encoder & Vector Renderer
    // ─────────────────────────────────────────────────────────────────────────
    private static readonly string[] Code128Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112"
    ];

    public static bool[] EncodeCode128B(string text)
    {
        var values = new List<int>(text.Length + 3) { 104 }; // Start Code B
        var checksum = 104;
        var pos = 1;
        foreach (var ch in text)
        {
            var ascii = ch is >= ' ' and <= '~' ? ch : '?';
            var val = ascii - 32;
            values.Add(val);
            checksum += val * pos++;
        }

        values.Add(checksum % 103);
        values.Add(106); // Stop

        var totalModules = 0;
        foreach (var v in values)
        {
            var pat = Code128Patterns[v];
            for (int i = 0; i < pat.Length; i++) totalModules += pat[i] - '0';
        }

        var bars = new bool[totalModules];
        var cursor = 0;
        foreach (var v in values)
        {
            var pat = Code128Patterns[v];
            var isBar = true;
            for (int i = 0; i < pat.Length; i++)
            {
                var width = pat[i] - '0';
                for (int w = 0; w < width; w++)
                {
                    bars[cursor++] = isBar;
                }
                isBar = !isBar;
            }
        }
        return bars;
    }

    private static void DrawCode128B(SKCanvas canvas, string text, float x, float y, float width, float height)
    {
        if (string.IsNullOrEmpty(text) || width <= 4f || height <= 4f) return;
        var modules = EncodeCode128B(text);
        if (modules.Length == 0) return;

        var quietModules = 10;
        var moduleW = width / (modules.Length + quietModules * 2);
        var startX = x + quietModules * moduleW;

        using var barPaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Fill,
            IsAntialias = false
        };

        int i = 0;
        while (i < modules.Length)
        {
            if (!modules[i]) { i++; continue; }
            int start = i;
            while (i < modules.Length && modules[i]) i++;
            var bx = startX + start * moduleW;
            var bw = (i - start) * moduleW;
            canvas.DrawRect(bx, y, bw, height, barPaint);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Drawing Helpers (SkiaSharp 3.x SKFont APIs — zero deprecation warnings)
    // ─────────────────────────────────────────────────────────────────────────
    private static string ResolveStoreName(AppCustomizationSettings? profile, AppBrandConfig brand) =>
        !string.IsNullOrWhiteSpace(profile?.StoreName) ? profile.StoreName.Trim() : brand.StoreName;

    private static string FormatNum(decimal value) =>
        value.ToString("N2", CultureInfo.InvariantCulture);

    private static SKPaint FillPaint(SKColor color) => new()
    {
        Color = color,
        Style = SKPaintStyle.Fill,
        IsAntialias = true
    };

    private static SKPaint StrokePaint(SKColor color, float width) => new()
    {
        Color = color,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = width,
        IsAntialias = true
    };

    private static void DrawText(
        SKCanvas canvas,
        string text,
        float x,
        float y,
        SKFont font,
        SKColor color,
        SKTextAlign align = SKTextAlign.Left)
    {
        if (string.IsNullOrEmpty(text)) return;
        var paint = s_textPaint ??= new SKPaint { IsAntialias = true };
        paint.Color = color;
        canvas.DrawText(text, x, y, align, font, paint);
    }

    private static void DrawLine(SKCanvas canvas, float x1, float y1, float x2, float y2, SKColor color, float width)
    {
        var paint = s_strokePaint ??= new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true };
        paint.Color = color;
        paint.StrokeWidth = width;
        paint.PathEffect = null;
        canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    private static void DrawDashedLine(SKCanvas canvas, float x1, float y1, float x2, float y2, SKColor color, float width)
    {
        using var paint = StrokePaint(color, width);
        paint.PathEffect = SKPathEffect.CreateDash([3f, 2f], 0f);
        canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        void AppendHardWrapped(string token)
        {
            if (font.MeasureText(token) <= maxWidth || maxWidth <= 8f)
            {
                result.Add(token);
                return;
            }
            var start = 0;
            while (start < token.Length)
            {
                var len = 1;
                while (start + len <= token.Length && font.MeasureText(token.AsSpan(start, len)) <= maxWidth)
                {
                    len++;
                }
                if (len > 1) len--;
                result.Add(token.Substring(start, len));
                start += len;
            }
        }

        var paragraphs = text.Replace("\r\n", "\n").Split('\n');
        foreach (var para in paragraphs)
        {
            var words = para.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;

            var current = string.Empty;
            foreach (var word in words)
            {
                if (current.Length == 0)
                {
                    if (font.MeasureText(word) <= maxWidth)
                    {
                        current = word;
                    }
                    else
                    {
                        AppendHardWrapped(word);
                    }
                    continue;
                }

                var candidate = $"{current} {word}";
                if (font.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                }
                else
                {
                    result.Add(current);
                    if (font.MeasureText(word) <= maxWidth)
                    {
                        current = word;
                    }
                    else
                    {
                        AppendHardWrapped(word);
                        current = string.Empty;
                    }
                }
            }
            if (current.Length > 0)
            {
                result.Add(current);
            }
        }

        return result;
    }

    private static string TruncateToWidth(string text, SKFont font, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || font.MeasureText(text) <= maxWidth) return text;
        const string ellipsis = "…";
        var len = text.Length;
        while (len > 1 && font.MeasureText(text[..len] + ellipsis) > maxWidth)
        {
            len--;
        }
        return text[..len] + ellipsis;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // SHIFT X-REPORT / Z-REPORT / EOD SUMMARY (80mm thermal or A4)
    // ─────────────────────────────────────────────────────────────────────────
    public static byte[] RenderShiftReportPdf(
        string reportType,
        string storeName,
        string locationName,
        string cashier,
        DateTimeOffset generatedAt,
        decimal openingCash,
        decimal cashIn,
        decimal cashOut,
        decimal expectedCash,
        decimal? countedCash,
        decimal? variance,
        IReadOnlyList<(string Label, decimal Amount)> breakdown,
        string currency,
        bool thermal80mm = true)
    {
        using var stream = new MemoryStream();
        using var doc = SKDocument.CreatePdf(stream);

        var sym = string.Equals(currency, "BDT", StringComparison.OrdinalIgnoreCase) ? "৳" : $"{currency} ";
        string Fmt(decimal v) => $"{sym}{v:N2}";

        var pageW = thermal80mm ? ThermalWidth : A4Width;
        var margin = thermal80mm ? ThermalMargin : A4Margin;
        var contentW = pageW - margin * 2f;
        var rowH = thermal80mm ? 14f : 20f;
        var estH = (thermal80mm ? 220f : 340f) + breakdown.Count * rowH + (countedCash.HasValue ? rowH * 2f : 0f);
        var pageH = thermal80mm ? Math.Max(260f, estH) : A4Height;

        using var fTitle = new SKFont(BoldFace, thermal80mm ? 12f : 18f);
        using var fSub = new SKFont(BoldFace, thermal80mm ? 9f : 11f);
        using var fBody = new SKFont(RegularFace, thermal80mm ? 8f : 10f);
        using var fBold = new SKFont(BoldFace, thermal80mm ? 8.5f : 10.5f);
        using var fSmall = new SKFont(RegularFace, thermal80mm ? 7f : 8.5f);

        using var canvas = doc.BeginPage(pageW, pageH);
        canvas.Clear(SKColors.White);

        var x0 = margin;
        var xR = pageW - margin;
        var y = margin + (thermal80mm ? 12f : 24f);

        DrawText(canvas, storeName.ToUpperInvariant(), pageW / 2f, y, fTitle, InkBlack, SKTextAlign.Center);
        y += thermal80mm ? 14f : 20f;
        DrawText(canvas, reportType.ToUpperInvariant(), pageW / 2f, y, fSub, AccentSky, SKTextAlign.Center);
        y += thermal80mm ? 13f : 18f;
        DrawLine(canvas, x0, y, xR, y, InkBlack, 1.2f);
        y += rowH;

        void Kv(string label, string value, SKFont font, SKColor color)
        {
            DrawText(canvas, TruncateToWidth(label, font, contentW * 0.62f), x0, y, font, InkMuted);
            DrawText(canvas, value, xR, y, font, color, SKTextAlign.Right);
            y += rowH;
        }

        Kv("Location", locationName, fBody, InkBlack);
        Kv("Cashier", cashier, fBody, InkBlack);
        Kv("Printed", generatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), fBody, InkBlack);
        y += 2f;
        DrawLine(canvas, x0, y - 4f, xR, y - 4f, RuleMed, 0.75f);

        Kv("Opening Cash", Fmt(openingCash), fBody, InkBlack);
        Kv("Cash In (+)", Fmt(cashIn), fBody, SuccessGreen);
        Kv("Cash Out (−)", Fmt(cashOut), fBody, DangerRed);
        DrawLine(canvas, x0, y - 4f, xR, y - 4f, InkBlack, 1.0f);
        y += 2f;
        Kv("EXPECTED CASH", Fmt(expectedCash), fBold, InkBlack);

        if (countedCash.HasValue)
        {
            Kv("Counted Cash", Fmt(countedCash.Value), fBold, InkBlack);
            var v = variance ?? (countedCash.Value - expectedCash);
            Kv("Variance", Fmt(v), fBold, v == 0m ? SuccessGreen : v < 0m ? DangerRed : AmberWarn);
        }

        if (breakdown.Count > 0)
        {
            y += 6f;
            DrawLine(canvas, x0, y - 4f, xR, y - 4f, RuleLight, 0.75f);
            DrawText(canvas, "SUMMARY BREAKDOWN", x0, y, fSmall, InkLight);
            y += rowH - 2f;
            foreach (var (lbl, amt) in breakdown)
            {
                Kv(lbl, Fmt(amt), fBody, InkDark);
            }
        }

        y += 10f;
        DrawLine(canvas, x0, y - 4f, xR, y - 4f, RuleLight, 0.75f);
        DrawText(canvas, $"Generated by {_GetBrandFallback(storeName)}", pageW / 2f, y + 6f, fSmall, InkLight, SKTextAlign.Center);

        doc.EndPage();
        doc.Close();
        return stream.ToArray();
    }

    private static string _GetBrandFallback(string storeName) =>
        string.IsNullOrWhiteSpace(storeName) ? "RetailPOS" : storeName;
}
