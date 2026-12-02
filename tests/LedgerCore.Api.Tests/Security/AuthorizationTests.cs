using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LedgerCore.Api.Accounts;
using LedgerCore.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Api.Tests.Security;

public sealed class AuthorizationTests : IAsyncDisposable
{
    private const string AccountsPage = "/accounts?page=1&pageSize=10";
    private const string SomeIban = "PT50 0002 0123 1234 5678 9015 4";

    private readonly LedgerApi _api = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_without_a_token_gets_401()
    {
        using var client = ClientAs(null);

        var response = await client.GetAsync(AccountsPage, Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Health_checks_need_no_token()
    {
        using var client = ClientAs(null);

        var response = await client.GetAsync("/alive", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(ApiAuthorization.ReadScope, null)]
    [InlineData(null, ApiAuthorization.ViewerRole)]
    public async Task A_reader_can_list_accounts_but_not_open_one(string? scope, string? roles)
    {
        using var client = ClientAs(LedgerApi.Caller(scope, roles));

        var listed = await client.GetAsync(AccountsPage, Token);
        var opened = await client.PostAsJsonAsync("/accounts", new OpenAccountRequest(SomeIban, "EUR"), Token);

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, opened.StatusCode);
    }

    [Fact]
    public async Task A_reader_cannot_move_money()
    {
        using var client = ClientAs(LedgerApi.Caller(ApiAuthorization.ReadScope));

        var response = await client.PostAsJsonAsync(
            "/transfers", new { from = Guid.NewGuid(), to = Guid.NewGuid(), amount = 10m, currency = "EUR" }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_write_scope_alone_can_open_an_account_and_list_accounts()
    {
        using var client = ClientAs(LedgerApi.Caller(ApiAuthorization.WriteScope));

        var opened = await client.PostAsJsonAsync("/accounts", new OpenAccountRequest(SomeIban, "EUR"), Token);
        var read = await client.GetAsync(AccountsPage, Token);

        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task A_token_with_an_unrelated_scope_is_forbidden()
    {
        using var client = ClientAs(LedgerApi.Caller("profile email"));

        var response = await client.GetAsync(AccountsPage, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void Every_route_outside_health_and_the_api_docs_asks_for_a_policy()
    {
        using var withAdmin = _api.WithWebHostBuilder(host => host.UseSetting("Admin:Enabled", "true"));
        var routes = withAdmin.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.Contains(routes, route => route.RoutePattern.RawText?.StartsWith("/admin/", StringComparison.Ordinal) == true);

        var open = routes
            .Where(route => route.Metadata.GetMetadata<IAuthorizeData>() is null)
            .Select(route => route.RoutePattern.RawText)
            .Where(pattern => pattern is not ("/health" or "/alive") && !IsApiDocs(pattern));

        Assert.Empty(open);
    }

    public ValueTask DisposeAsync() => _api.DisposeAsync();

    // the OpenAPI document and the dev-only Scalar page describe the API, they read no data
    private static bool IsApiDocs(string? pattern) =>
        pattern is not null
        && (pattern.StartsWith("/openapi/", StringComparison.Ordinal) || pattern.StartsWith("/scalar/", StringComparison.Ordinal));

    private HttpClient ClientAs(AuthenticationHeaderValue? caller)
    {
        var client = _api.CreateClient();
        client.DefaultRequestHeaders.Authorization = caller;
        return client;
    }
}
