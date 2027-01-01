using POSApp.Maui.Services;

namespace POSApp.Tests.Unit.Services;

public class WhatsAppShareServiceTests
{
    [Test]
    public async Task NormalizeBdPhone_HandlesLocalInternationalAndFormatting()
    {
        await WhatsAppShareService.NormalizeBdPhone("01712345678").Should().BeEqualTo("8801712345678");
        await WhatsAppShareService.NormalizeBdPhone("+880 1712-345678").Should().BeEqualTo("8801712345678");
        await WhatsAppShareService.NormalizeBdPhone("008801812345678").Should().BeEqualTo("8801812345678");
        await WhatsAppShareService.NormalizeBdPhone("1912345678").Should().BeEqualTo("8801912345678");
        await WhatsAppShareService.NormalizeBdPhone("").Should().BeNull();
        await WhatsAppShareService.NormalizeBdPhone("   ").Should().BeNull();
        await WhatsAppShareService.NormalizeBdPhone("123").Should().BeNull();
    }

    [Test]
    public async Task BuildWhatsAppUrl_EncodesMessageAndHandlesMissingPhone()
    {
        var withPhone = WhatsAppShareService.BuildWhatsAppUrl("01712345678", "Invoice #42 Total: ৳500");
        await withPhone.StartsWith("https://wa.me/8801712345678?text=", StringComparison.Ordinal).Should().BeTrue();
        await withPhone.Contains("Invoice%20%2342", StringComparison.Ordinal).Should().BeTrue();

        var noPhone = WhatsAppShareService.BuildWhatsAppUrl(null, "Hello");
        await noPhone.Should().BeEqualTo("https://wa.me/?text=Hello");
    }
}
