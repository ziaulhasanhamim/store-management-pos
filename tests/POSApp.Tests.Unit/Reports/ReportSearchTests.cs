using POSApp.Client.Enums;
using POSApp.Services;

namespace POSApp.Tests.Unit.Reports;

public class ReportSearchTests
{
    [Test]
    public async Task Parse_EmptyOrWhitespace_ReturnsEmpty()
    {
        await ReportSearch.Parse(null).Should().BeEmpty();
        await ReportSearch.Parse("").Should().BeEmpty();
        await ReportSearch.Parse("   ").Should().BeEmpty();
    }

    [Test]
    public async Task Parse_SplitsPlainAndQuotedTokens()
    {
        var tokens = ReportSearch.Parse("""h57 "smart watch" bkash""");

        await tokens.Count.Should().BeEqualTo(3);
        await tokens[0].Should().BeEqualTo(new ReportSearchToken(null, "h57"));
        await tokens[1].Should().BeEqualTo(new ReportSearchToken(null, "smart watch"));
        await tokens[2].Should().BeEqualTo(new ReportSearchToken(null, "bkash"));
    }

    [Test]
    public async Task Parse_NormalizesFieldAliasesAndQuotedFieldValues()
    {
        var tokens = ReportSearch.Parse("""sup:"NN Gadget" cat:watch SKU:12345 loc:Main receipt:#42""");

        await tokens.Count.Should().BeEqualTo(5);
        await tokens[0].Should().BeEqualTo(new ReportSearchToken("supplier", "NN Gadget"));
        await tokens[1].Should().BeEqualTo(new ReportSearchToken("category", "watch"));
        await tokens[2].Should().BeEqualTo(new ReportSearchToken("barcode", "12345"));
        await tokens[3].Should().BeEqualTo(new ReportSearchToken("location", "Main"));
        await tokens[4].Should().BeEqualTo(new ReportSearchToken("reference", "#42"));
    }

    [Test]
    public async Task Parse_UnknownPrefix_PreservesAsPlainToken()
    {
        var tokens = ReportSearch.Parse("foo:bar");

        await tokens.Count.Should().BeEqualTo(1);
        await tokens[0].Should().BeEqualTo(new ReportSearchToken(null, "foo:bar"));
    }

    [Test]
    public async Task TryParseId_HandlesHashAndPositiveIntegers()
    {
        await ReportSearch.TryParseId("42").Should().BeEqualTo(42);
        await ReportSearch.TryParseId("#42").Should().BeEqualTo(42);
        await ReportSearch.TryParseId("  #105 ").Should().BeEqualTo(105);
        await ReportSearch.TryParseId("0").Should().BeEqualTo(-1);
        await ReportSearch.TryParseId("abc").Should().BeEqualTo(-1);
    }

    [Test]
    public async Task MatchPaymentMethods_ResolvesAliases()
    {
        await ReportSearch.MatchPaymentMethods("cash").Should().Contain(PaymentMethod.Cash);
        await ReportSearch.MatchPaymentMethods("bkash").Should().Contain(PaymentMethod.MobileWallet);
        await ReportSearch.MatchPaymentMethods("visa").Should().Contain(PaymentMethod.Card);
        await ReportSearch.MatchPaymentMethods("bank").Should().Contain(PaymentMethod.BankTransfer);
        await ReportSearch.MatchPaymentMethods("zzzzzz").Should().BeEmpty();
    }

    [Test]
    public async Task HasField_MatchesNullOrMatchingCanonicalField()
    {
        var plain = new ReportSearchToken(null, "abc");
        var supplier = new ReportSearchToken("supplier", "nn");

        await ReportSearch.HasField(plain, "supplier", "category").Should().BeEqualTo(true);
        await ReportSearch.HasField(supplier, "supplier", "product").Should().BeEqualTo(true);
        await ReportSearch.HasField(supplier, "category", "product").Should().BeEqualTo(false);
    }
}
