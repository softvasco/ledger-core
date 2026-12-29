using LedgerCore.Functions.Webhooks;

namespace LedgerCore.Functions.Tests.Webhooks;

public class WebhookSignatureTests
{
    // the example from the Standard Webhooks reference libraries
    [Theory]
    [InlineData("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw")]
    [InlineData("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw")]
    public void It_gives_the_signature_the_standard_libraries_expect(string secret)
    {
        var signature = new WebhookSignature(secret).Sign(
            "msg_p5jXN8AQM9LWM0D4loKWxJek", DateTimeOffset.FromUnixTimeSeconds(1614265330), """{"test": 2432232314}""");

        Assert.Equal("v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=", signature);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("c2hvcnQ=")]
    public void A_secret_that_is_not_base64_or_too_short_is_refused(string secret) =>
        Assert.Throws<FormatException>(() => new WebhookSignature(secret));
}
