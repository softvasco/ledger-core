using System.Net;
using System.Net.Http.Json;
using LedgerCore.Api.RateLimiting;
using LedgerCore.Api.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Api.Tests.RateLimiting;

public sealed class ClientRateLimitTests : IAsyncDisposable
{
    private const string AccountsPage = "/accounts?page=1&pageSize=10";
    private const string FirstClient = "203.0.113.10";
    private const string SecondClient = "203.0.113.20";

    private readonly LimitedApi _api = new(permitLimit: 2);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_client_over_its_limit_gets_a_429_problem_with_retry_after()
    {
        using var client = _api.ClientFrom(FirstClient);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(AccountsPage, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(AccountsPage, Token)).StatusCode);
        var rejected = await client.GetAsync(AccountsPage, Token);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemDetails>(Token);
        Assert.Equal(ClientRateLimiting.RateLimitedCode, problem!.Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task One_busy_client_does_not_use_up_another_clients_window()
    {
        using var busy = _api.ClientFrom(FirstClient);
        using var quiet = _api.ClientFrom(SecondClient);

        for (var i = 0; i < 3; i++)
        {
            await busy.GetAsync(AccountsPage, Token);
        }

        Assert.Equal(HttpStatusCode.OK, (await quiet.GetAsync(AccountsPage, Token)).StatusCode);
    }

    [Fact]
    public async Task Two_callers_behind_one_address_each_get_their_own_window()
    {
        using var busy = _api.ClientFrom(FirstClient, subject: "billing-service");
        using var quiet = _api.ClientFrom(FirstClient, subject: "reporting-service");

        for (var i = 0; i < 3; i++)
        {
            await busy.GetAsync(AccountsPage, Token);
        }

        Assert.Equal(HttpStatusCode.OK, (await quiet.GetAsync(AccountsPage, Token)).StatusCode);
    }

    [Fact]
    public async Task One_caller_spread_over_two_addresses_shares_one_window()
    {
        using var first = _api.ClientFrom(FirstClient, subject: "billing-service");
        using var second = _api.ClientFrom(SecondClient, subject: "billing-service");

        await first.GetAsync(AccountsPage, Token);
        await first.GetAsync(AccountsPage, Token);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await second.GetAsync(AccountsPage, Token)).StatusCode);
    }

    [Fact]
    public async Task Health_checks_are_never_limited()
    {
        using var client = _api.ClientFrom(FirstClient);

        for (var i = 0; i < 3; i++)
        {
            await client.GetAsync(AccountsPage, Token);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive", Token)).StatusCode);
    }

    public ValueTask DisposeAsync() => _api.DisposeAsync();

    private sealed class LimitedApi(int permitLimit) : LedgerApi
    {
        private const string ClientAddressHeader = "X-Test-Client-Address";

        public HttpClient ClientFrom(string address, string? subject = null)
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add(ClientAddressHeader, address);
            if (subject is not null)
            {
                client.DefaultRequestHeaders.Authorization = Caller(roles: ApiAuthorization.OperatorRole, subject: subject);
            }

            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<ClientRateLimitOptions>(limits => limits.PermitLimit = permitLimit);

                // the test server has no socket, so each test client says which address it comes from
                services.AddSingleton<IStartupFilter>(new ClientAddressFilter(ClientAddressHeader));
            });
        }
    }

    private sealed class ClientAddressFilter(string header) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[header].ToString());
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
