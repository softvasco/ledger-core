using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Admin.Tests;

public sealed class OperatorTokenHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Api_calls_carry_the_signed_in_operators_access_token()
    {
        var authorization = await SendAsync(new HttpContextAccessor { HttpContext = SignedIn("operator-token") });

        Assert.Equal("Bearer", authorization?.Scheme);
        Assert.Equal("operator-token", authorization?.Parameter);
    }

    [Fact]
    public async Task Without_a_saved_token_the_call_goes_out_without_a_header()
    {
        var authorization = await SendAsync(new HttpContextAccessor { HttpContext = SignedIn(token: null) });

        Assert.Null(authorization);
    }

    [Fact]
    public async Task Outside_a_request_it_fails_instead_of_calling_anonymously()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(new HttpContextAccessor()));

        Assert.Contains("while it renders a request", error.Message, StringComparison.Ordinal);
    }

    private static async Task<AuthenticationHeaderValue?> SendAsync(IHttpContextAccessor accessor)
    {
        var api = new CapturingHandler();
        using var invoker = new HttpMessageInvoker(new OperatorTokenHandler(accessor) { InnerHandler = api });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://api/accounts");

        using var response = await invoker.SendAsync(request, Token);

        return api.Sent!.Headers.Authorization;
    }

    private static DefaultHttpContext SignedIn(string? token)
    {
        var properties = new AuthenticationProperties();
        if (token is not null)
        {
            properties.StoreTokens([new AuthenticationToken { Name = OperatorTokenHandler.AccessToken, Value = token }]);
        }

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity("cookie")), properties, "cookie");
        var services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(new SignedInAs(ticket))
            .BuildServiceProvider();
        return new DefaultHttpContext { RequestServices = services };
    }

    private sealed class SignedInAs(AuthenticationTicket ticket) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.Success(ticket));

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            throw new NotSupportedException();

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
