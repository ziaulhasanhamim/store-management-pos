using POSApp.Maui.Services;

namespace POSApp.Tests.Unit.Services;

public class BarcodeWedgeParserTests
{
    [Test]
    public async Task Parse_PlainBarcode_ReturnsProductQtyOne()
    {
        var result = BarcodeWedgeParser.Parse("8801234567890");
        await result.Should().NotBeNull();
        await result!.Kind.Should().BeEqualTo(BarcodeScanKind.Product);
        await result.Code.Should().BeEqualTo("8801234567890");
        await result.Quantity.Should().BeEqualTo(1m);
        await result.ReceiptId.Should().BeNull();
    }

    [Test]
    public async Task Parse_IntegerAndDecimalMultipliers_WorkForStarAndX()
    {
        var star = BarcodeWedgeParser.Parse("5*88012345");
        await star.Should().NotBeNull();
        await star!.Kind.Should().BeEqualTo(BarcodeScanKind.Product);
        await star.Quantity.Should().BeEqualTo(5m);
        await star.Code.Should().BeEqualTo("88012345");

        var xLower = BarcodeWedgeParser.Parse("3xABC-99");
        await xLower.Should().NotBeNull();
        await xLower!.Quantity.Should().BeEqualTo(3m);
        await xLower.Code.Should().BeEqualTo("ABC-99");

        var dec = BarcodeWedgeParser.Parse("2.5*ITEM01");
        await dec.Should().NotBeNull();
        await dec!.Quantity.Should().BeEqualTo(2.5m);
        await dec.Code.Should().BeEqualTo("ITEM01");

        var invalid = BarcodeWedgeParser.Parse("0*ITEM01");
        await invalid.Should().NotBeNull();
        await invalid!.Quantity.Should().BeEqualTo(1m);
        await invalid.Code.Should().BeEqualTo("0*ITEM01");
    }

    [Test]
    public async Task Parse_ReceiptBarcodes_DetectReceiptIdCaseInsensitively()
    {
        foreach (var raw in new[] { "POS 1234", "POS-1234", "pos 1234", " Pos-42 " })
        {
            var result = BarcodeWedgeParser.Parse(raw);
            await result.Should().NotBeNull();
            await result!.Kind.Should().BeEqualTo(BarcodeScanKind.Receipt);
            await result.ReceiptId.HasValue.Should().BeTrue();
        }

        var r1 = BarcodeWedgeParser.Parse("POS 1234");
        await r1!.ReceiptId!.Value.Should().BeEqualTo(1234);

        var r2 = BarcodeWedgeParser.Parse("pos-987");
        await r2!.ReceiptId!.Value.Should().BeEqualTo(987);

        var notReceipt = BarcodeWedgeParser.Parse("POST-123");
        await notReceipt!.Kind.Should().BeEqualTo(BarcodeScanKind.Product);
    }

    [Test]
    public async Task Detector_FastBurstTerminatedByEnter_ReturnsPayload()
    {
        var detector = new BarcodeWedgeDetector();
        string? detected = null;
        long t = 1000;
        foreach (var ch in "88012345")
        {
            detected = detector.ProcessChar(ch, t);
            await detected.Should().BeNull();
            t += 12; // 12ms per char (< 45ms)
        }
        detected = detector.ProcessChar('\r', t + 5);
        await detected.Should().BeEqualTo("88012345");
    }

    [Test]
    public async Task Detector_SlowTypingOrTooShort_ReturnsNull()
    {
        var detector = new BarcodeWedgeDetector();
        long t = 0;
        foreach (var ch in "880123")
        {
            detector.ProcessChar(ch, t);
            t += 120; // Slow human typing (> 45ms)
        }
        await detector.ProcessChar('\n', t).Should().BeNull();

        detector.Reset();
        detector.ProcessChar('A', 0);
        detector.ProcessChar('B', 10);
        detector.ProcessChar('C', 20);
        await detector.ProcessChar('\r', 30).Should().BeNull(); // Length 3 < 4
    }
}
