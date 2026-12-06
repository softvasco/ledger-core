using System.Net;
using LedgerCore.Api.Security;

namespace LedgerCore.Api.Tests.Security;

public sealed class SecurityHeadersTests : IAsyncDisposable
{
    private readonly LedgerApi _api = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/accounts?page=1&pageSize=10")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/alive")]
    public async Task Every_response_tells_the_browser_not_to_sniff_or_embed_it(string path)
    {
        using var client = _api.CreateClient();

        var response = await client.GetAsync(path, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task Error_responses_carry_the_headers_too()
    {
        using var client = _api.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;

        var response = await client.GetAsync("/accounts?page=1&pageSize=10", Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    public ValueTask DisposeAsync() => _api.DisposeAsync();

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal(SecurityHeaders.NoSniff, Assert.Single(response.Headers.GetValues(SecurityHeaders.ContentTypeOptions)));
        Assert.Equal(SecurityHeaders.SameOrigin, Assert.Single(response.Headers.GetValues(SecurityHeaders.ResourcePolicy)));
    }
}
