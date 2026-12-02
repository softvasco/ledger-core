using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LedgerCore.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LedgerCore.Api.Tests;

/// <summary>The API behind a test sign-in; clients are operators by default.</summary>
public class LedgerApi : WebApplicationFactory<Program>
{
    public static AuthenticationHeaderValue Caller(string? scope = null, string? roles = null, string? subject = null) =>
        new(TestCaller.SchemeName, $"{ApiAuthorization.ScopeClaim}={scope};{ApiAuthorization.RolesClaim}={roles};sub={subject}");

    public static AuthenticationHeaderValue Operator { get; } = Caller(roles: ApiAuthorization.OperatorRole);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // the real bearer setup must still pass its start-up check, it just never sees a token here
        builder.UseSetting("Auth:Authority", "https://login.example.test/realms/ledger");
        builder.UseSetting("Auth:Audience", "ledger-api");
        builder.ConfigureTestServices(services => services
            .AddAuthentication(TestCaller.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestCaller>(TestCaller.SchemeName, null));
    }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Authorization = Operator;
    }

    private sealed class TestCaller(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
                || header.Scheme != SchemeName)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = (header.Parameter ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Where(pair => pair.Length == 2 && pair[1].Length > 0)
                .SelectMany(pair => pair[0] == ApiAuthorization.RolesClaim
                    ? pair[1].Split(',').Select(role => new Claim(pair[0], role))
                    : [new Claim(pair[0], pair[1])])
                .Append(new Claim("preferred_username", "test-caller"));

            var identity = new ClaimsIdentity(claims, SchemeName, "preferred_username", ApiAuthorization.RolesClaim);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
