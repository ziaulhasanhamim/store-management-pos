using System.Security.Cryptography;
using POSApp.Security;

namespace POSApp.Tests.Unit.Security;

public class MobileAuthCodeStoreTests
{
    private sealed class FakeTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static (string Verifier, string Challenge) CreatePkcePair()
    {
        var verifier = MobileAuthCodeStore.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = MobileAuthCodeStore.ComputeCodeChallenge(verifier);
        return (verifier, challenge);
    }

    [Test]
    [Arguments("http://127.0.0.1:54321/auth/callback")]
    [Arguments("http://localhost:8080/auth/callback")]
    [Arguments("retailpos://auth/callback")]
    public async Task IssueAndTryConsume_ValidInputs_ReturnsUserId(string redirectUri)
    {
        var store = new MobileAuthCodeStore();
        var (verifier, challenge) = CreatePkcePair();

        var code = store.Issue(userId: 42, redirectUri, challenge);
        var consumed = store.TryConsume(code, redirectUri, verifier, out var userId);

        await consumed.Should().BeTrue();
        await userId.Should().BeEqualTo(42);
    }

    [Test]
    public async Task TryConsume_ReusedCode_ReturnsFalse()
    {
        var store = new MobileAuthCodeStore();
        var (verifier, challenge) = CreatePkcePair();
        const string redirectUri = "http://127.0.0.1:41234/auth/callback";

        var code = store.Issue(7, redirectUri, challenge);

        var first = store.TryConsume(code, redirectUri, verifier, out var firstUserId);
        var second = store.TryConsume(code, redirectUri, verifier, out var secondUserId);

        await first.Should().BeTrue();
        await firstUserId.Should().BeEqualTo(7);
        await second.Should().BeFalse();
        await secondUserId.Should().BeEqualTo(0);
    }

    [Test]
    public async Task TryConsume_ExpiredCode_ReturnsFalse()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new MobileAuthCodeStore(clock, TimeSpan.FromSeconds(90));
        var (verifier, challenge) = CreatePkcePair();
        const string redirectUri = "retailpos://auth/callback";

        var code = store.Issue(9, redirectUri, challenge);
        clock.Advance(TimeSpan.FromSeconds(91));

        var consumed = store.TryConsume(code, redirectUri, verifier, out var userId);

        await consumed.Should().BeFalse();
        await userId.Should().BeEqualTo(0);
    }

    [Test]
    public async Task TryConsume_WrongRedirectUri_ReturnsFalseAndConsumesCode()
    {
        var store = new MobileAuthCodeStore();
        var (verifier, challenge) = CreatePkcePair();

        var code = store.Issue(11, "http://127.0.0.1:50001/auth/callback", challenge);

        var wrong = store.TryConsume(code, "http://127.0.0.1:50002/auth/callback", verifier, out var wrongUserId);
        var replay = store.TryConsume(code, "http://127.0.0.1:50001/auth/callback", verifier, out var replayUserId);

        await wrong.Should().BeFalse();
        await wrongUserId.Should().BeEqualTo(0);
        await replay.Should().BeFalse();
        await replayUserId.Should().BeEqualTo(0);
    }

    [Test]
    public async Task TryConsume_WrongCodeVerifier_ReturnsFalseAndConsumesCode()
    {
        var store = new MobileAuthCodeStore();
        var (verifier, challenge) = CreatePkcePair();
        var (otherVerifier, _) = CreatePkcePair();
        const string redirectUri = "retailpos://auth/callback";

        var code = store.Issue(15, redirectUri, challenge);

        var wrong = store.TryConsume(code, redirectUri, otherVerifier, out var wrongUserId);
        var replay = store.TryConsume(code, redirectUri, verifier, out var replayUserId);

        await wrong.Should().BeFalse();
        await wrongUserId.Should().BeEqualTo(0);
        await replay.Should().BeFalse();
        await replayUserId.Should().BeEqualTo(0);
    }

    [Test]
    [Arguments("http://127.0.0.1:1/auth/callback", true)]
    [Arguments("http://127.0.0.1:65535/auth/callback", true)]
    [Arguments("http://localhost:5168/auth/callback", true)]
    [Arguments("http://127.0.0.1:80/auth/callback", true)]
    [Arguments("retailpos://auth/callback", true)]
    [Arguments(null, false)]
    [Arguments("", false)]
    [Arguments("   ", false)]
    [Arguments("http://127.0.0.1/auth/callback", false)]
    [Arguments("http://127.0.0.1:0/auth/callback", false)]
    [Arguments("http://127.0.0.1:65536/auth/callback", false)]
    [Arguments("https://127.0.0.1:5000/auth/callback", false)]
    [Arguments("http://example.com:5000/auth/callback", false)]
    [Arguments("http://127.0.0.1:5000/other", false)]
    [Arguments("http://127.0.0.1:5000/auth/callback?extra=1", false)]
    [Arguments("http://127.0.0.1:5000/auth/callback#frag", false)]
    [Arguments("http://127.0.0.1:5000/auth/callback#", false)]
    [Arguments("http://user:pass@127.0.0.1:5000/auth/callback", false)]
    [Arguments("retailpos://auth/callback?x=1", false)]
    [Arguments("retailpos://auth/callback#frag", false)]
    [Arguments("retailpos://user@auth/callback", false)]
    [Arguments("retailpos://auth:80/callback", false)]
    [Arguments("retailpos://other/callback", false)]
    [Arguments("retailpos://auth/other", false)]
    [Arguments("other://auth/callback", false)]
    public async Task IsAllowedRedirectUri_ValidatesStrictly(string? uri, bool expected)
    {
        var result = MobileAuthCodeStore.IsAllowedRedirectUri(uri);
        await result.Should().BeEqualTo(expected);
    }
}
