using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace LedgerCore.Admin.Tests;

public sealed class AccessTokenRefresherTests : IDisposable
{
    private const string TokenEndpoint = "https://login.test/realms/ledger/protocol/openid-connect/token";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.Zero));
    private readonly FakeTokenEndpoint _provider = new();
    private readonly HttpClient _backchannel;

    public AccessTokenRefresherTests() => _backchannel = new HttpClient(_provider);

    [Fact]
    public async Task A_token_with_minutes_left_is_left_alone()
    {
        var context = Validating(expiresIn: TimeSpan.FromMinutes(4));

        await Refresher().ValidateAsync(context);

        Assert.Null(_provider.Form);
        Assert.False(context.ShouldRenew);
        Assert.Equal("old-access", context.Properties.GetTokenValue(OperatorTokenHandler.AccessToken));
    }

    [Fact]
    public async Task A_token_about_to_expire_is_swapped_and_the_cookie_rewritten()
    {
        _provider.Answer(HttpStatusCode.OK, """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":300}""");
        var context = Validating(expiresIn: TimeSpan.FromSeconds(10));

        await Refresher().ValidateAsync(context);

        Assert.Contains("grant_type=refresh_token", _provider.Form, StringComparison.Ordinal);
        Assert.Contains("refresh_token=old-refresh", _provider.Form, StringComparison.Ordinal);
        Assert.Contains("client_id=ledger-admin", _provider.Form, StringComparison.Ordinal);
        Assert.True(context.ShouldRenew);
        Assert.Equal("new-access", context.Properties.GetTokenValue(OperatorTokenHandler.AccessToken));
        Assert.Equal("new-refresh", context.Properties.GetTokenValue(AccessTokenRefresher.RefreshToken));
        Assert.Equal(
            _time.GetUtcNow().AddMinutes(5),
            DateTimeOffset.Parse(context.Properties.GetTokenValue(AccessTokenRefresher.ExpiresAt)!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_refused_refresh_signs_the_operator_out()
    {
        _provider.Answer(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
        var context = Validating(expiresIn: TimeSpan.FromSeconds(-5));

        await Refresher().ValidateAsync(context);

        Assert.Null(context.Principal);
        Assert.True(((SignOutRecorder)context.HttpContext.RequestServices.GetRequiredService<IAuthenticationService>()).SignedOut);
    }

    public void Dispose()
    {
        _backchannel.Dispose();
        _provider.Dispose();
    }

    private AccessTokenRefresher Refresher()
    {
        var options = new OpenIdConnectOptions
        {
            ClientId = "ledger-admin",
            Backchannel = _backchannel,
            ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new() { TokenEndpoint = TokenEndpoint }),
        };
        return new AccessTokenRefresher(new FixedOptions(options), _time);
    }

    private CookieValidatePrincipalContext Validating(TimeSpan expiresIn)
    {
        var properties = new AuthenticationProperties();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = OperatorTokenHandler.AccessToken, Value = "old-access" },
            new AuthenticationToken { Name = AccessTokenRefresher.RefreshToken, Value = "old-refresh" },
            new AuthenticationToken
            {
                Name = AccessTokenRefresher.ExpiresAt,
                Value = _time.GetUtcNow().Add(expiresIn).ToString("o", CultureInfo.InvariantCulture),
            },
        ]);

        var services = new ServiceCollection().AddSingleton<IAuthenticationService>(new SignOutRecorder()).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity("cookie")), properties, scheme.Name);
        return new CookieValidatePrincipalContext(http, scheme, new CookieAuthenticationOptions(), ticket);
    }

    private sealed class FixedOptions(OpenIdConnectOptions options) : IOptionsMonitor<OpenIdConnectOptions>
    {
        public OpenIdConnectOptions CurrentValue => options;

        public OpenIdConnectOptions Get(string? name) => options;

        public IDisposable? OnChange(Action<OpenIdConnectOptions, string?> listener) => null;
    }

    private sealed class FakeTokenEndpoint : HttpMessageHandler
    {
        private HttpStatusCode _status = HttpStatusCode.InternalServerError;
        private string _json = "{}";

        public string? Form { get; private set; }

        public void Answer(HttpStatusCode status, string json) => (_status, _json) = (status, json);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(TokenEndpoint, request.RequestUri?.ToString());
            Form = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(_status) { Content = new StringContent(_json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class SignOutRecorder : IAuthenticationService
    {
        public bool SignedOut { get; private set; }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            SignedOut = scheme == CookieAuthenticationDefaults.AuthenticationScheme;
            return Task.CompletedTask;
        }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => throw new NotSupportedException();

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            throw new NotSupportedException();
    }
}
