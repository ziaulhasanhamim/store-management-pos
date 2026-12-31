using System.Diagnostics;
using POSApp.Maui.Components;

namespace POSApp.Maui.Services;

/// <summary>
/// Cross-platform native PDF print and save/share service.
/// On macOS, opens the real native NSPrintOperation print dialog via PdfKit/AppKit.
/// </summary>
public sealed class NativePrintService(DeviceEssentials essentials)
{
    public async Task<bool> PrintPdfAsync(byte[] pdfBytes, string fileName, string jobTitle = "Print Document")
    {
        if (pdfBytes.Length == 0)
        {
            return false;
        }

        var safeName = SanitizePdfFileName(fileName);

#if MACOS
        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "RetailPOS_Print");
            Directory.CreateDirectory(tempDir);
            var fullPath = Path.Combine(tempDir, safeName);
            await File.WriteAllBytesAsync(fullPath, pdfBytes);

            var tcs = new TaskCompletionSource<bool>();
            UiHelpers.OnMainThread(() =>
            {
                try
                {
                    using var url = Foundation.NSUrl.FromFilename(fullPath);
                    using var pdfDoc = new PdfKit.PdfDocument(url);
                    if (pdfDoc.PageCount == 0)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }

                    using var printInfo = (AppKit.NSPrintInfo)AppKit.NSPrintInfo.SharedPrintInfo.Copy();
                    printInfo.HorizontalPagination = AppKit.NSPrintingPaginationMode.Fit;
                    printInfo.VerticalPagination = AppKit.NSPrintingPaginationMode.Auto;
                    printInfo.VerticallyCentered = false;
                    printInfo.TopMargin = 0;
                    printInfo.BottomMargin = 0;
                    printInfo.LeftMargin = 0;
                    printInfo.RightMargin = 0;

                    var firstPage = pdfDoc.GetPage(0);
                    if (firstPage is not null)
                    {
                        var bounds = firstPage.GetBoundsForBox(PdfKit.PdfDisplayBox.Media);
                        // For narrow 80mm thermal receipts, preserve paper width instead of scaling up to A4.
                        if (bounds.Width > 0 && bounds.Width <= 250)
                        {
                            printInfo.PaperSize = bounds.Size;
                            printInfo.Orientation = AppKit.NSPrintingOrientation.Portrait;
                        }
                    }

                    using var printOp = pdfDoc.GetPrintOperation(printInfo, PdfKit.PdfPrintScalingMode.ToFit, true);
                    if (printOp is null)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }

                    printOp.JobTitle = jobTitle;
                    printOp.ShowsPrintPanel = true;
                    printOp.ShowsProgressPanel = true;
                    var ok = printOp.RunOperation();
                    tcs.TrySetResult(ok);
                }
                catch
                {
                    tcs.TrySetResult(false);
                }
            });

            var printed = await tcs.Task;
            if (printed)
            {
                return true;
            }

            // Fallback: open in macOS Preview if direct NSPrintOperation could not run
            try
            {
                var psi = new ProcessStartInfo("open")
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add("-a");
                psi.ArgumentList.Add("Preview");
                psi.ArgumentList.Add(fullPath);
                Process.Start(psi);
                return true;
            }
            catch
            {
                return await essentials.SaveAndShareFileAsync(safeName, pdfBytes, jobTitle);
            }
        }
        catch
        {
            return await essentials.SaveAndShareFileAsync(safeName, pdfBytes, jobTitle);
        }
#else
        return await essentials.SaveAndShareFileAsync(safeName, pdfBytes, jobTitle);
#endif
    }

    public Task<bool> SaveOrSharePdfAsync(byte[] pdfBytes, string fileName, string? title = null)
    {
        if (pdfBytes.Length == 0)
        {
            return Task.FromResult(false);
        }

        var safeName = SanitizePdfFileName(fileName);
        return essentials.SaveAndShareFileAsync(safeName, pdfBytes, title ?? safeName);
    }

    private static string SanitizePdfFileName(string fileName)
    {
        var name = string.IsNullOrWhiteSpace(fileName) ? "document.pdf" : Path.GetFileName(fileName.Trim());
        if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            name += ".pdf";
        }
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(ch, '_');
        }
        return name;
    }
}
