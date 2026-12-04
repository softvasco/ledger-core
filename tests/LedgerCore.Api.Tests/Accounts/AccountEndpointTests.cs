using System.Net;
using System.Net.Http.Json;
using LedgerCore.Api.Accounts;
using LedgerCore.Api.Security;
using LedgerCore.Application.Projections;
using LedgerCore.Infrastructure.Accounts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Api.Tests.Accounts;

public sealed class AccountEndpointTests : IAsyncDisposable
{
    private const string SomeIban = "PT50 0002 0123 1234 5678 9015 4";

    private readonly LedgerApi _factory = new();
    private readonly HttpClient _client;

    public AccountEndpointTests() => _client = _factory.CreateClient();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Opening_an_account_answers_201_with_where_to_read_it()
    {
        var response = await _client.PostAsJsonAsync("/accounts", new OpenAccountRequest(SomeIban, "EUR"), Token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var opened = await response.Content.ReadFromJsonAsync<AccountOpenedResponse>(Token);
        Assert.EndsWith($"/accounts/{opened!.Id}", response.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deposits_and_withdrawals_answer_with_the_balance_after_them()
    {
        var id = await OpenAsync();

        var deposited = await PostAmountAsync(id, "deposits", 100m);
        var withdrawn = await PostAmountAsync(id, "withdrawals", 40.5m);

        Assert.Equal(new BalanceResponse(100m, "EUR"), await deposited.Content.ReadFromJsonAsync<BalanceResponse>(Token));
        Assert.Equal(new BalanceResponse(59.5m, "EUR"), await withdrawn.Content.ReadFromJsonAsync<BalanceResponse>(Token));
    }

    [Fact]
    public async Task Amounts_go_out_with_the_currency_minor_units_however_they_were_sent()
    {
        var id = await OpenAsync();

        var response = await PostAmountAsync(id, "deposits", 100m);

        Assert.Equal("{\"balance\":100.00,\"currency\":\"EUR\"}", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Overdrawing_is_a_conflict_problem_with_the_error_code()
    {
        var id = await OpenAsync();

        var response = await PostAmountAsync(id, "withdrawals", 10m);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(409, problem.Status);
        Assert.Equal("account.insufficient_funds", problem.Extensions["code"]?.ToString());
        Assert.Contains("less than the", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Money_in_another_currency_is_422()
    {
        var id = await OpenAsync();

        var response = await _client.PostAsJsonAsync($"/accounts/{id}/deposits", new AmountRequest(5m, "USD"), Token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("account.currency_mismatch", (await ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task Money_on_an_unknown_account_is_a_404_problem()
    {
        var response = await PostAmountAsync(Guid.CreateVersion7(), "deposits", 1m);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("account.not_found", (await ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task Reading_an_unknown_account_is_a_404_problem()
    {
        var response = await _client.GetAsync($"/accounts/{Guid.CreateVersion7()}", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("account.not_found", (await ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task Every_bad_field_of_a_new_account_is_reported_at_once()
    {
        var response = await _client.PostAsJsonAsync("/accounts", new OpenAccountRequest("PT50 0000", "XYZ"), Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Token);
        Assert.Equal(["currency", "iban"], problem!.Errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_amount_finer_than_the_currency_is_400_before_it_reaches_the_ledger()
    {
        var id = await OpenAsync();

        var response = await PostAmountAsync(id, "deposits", 1.005m);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Token);
        Assert.Contains("amount", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Reading_an_account_shows_the_read_model_once_it_has_caught_up()
    {
        var id = await OpenAsync();
        await PostAmountAsync(id, "deposits", 25m);

        // the background catch-up runs on a timer; doing it here keeps the test deterministic
        await _factory.Services.GetRequiredService<ProjectionRunner>().CatchUpAsync(Token);
        var account = await _client.GetFromJsonAsync<AccountResponse>($"/accounts/{id}", Token);

        Assert.Equal(new AccountResponse(id, "PT50000201231234567890154", "EUR", "Open", 25m, 2), account);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task The_statement_pages_through_deposits_and_withdrawals_oldest_first()
    {
        var id = await OpenAsync();
        await PostAmountAsync(id, "deposits", 100m);
        await PostAmountAsync(id, "withdrawals", 30m);
        await PostAmountAsync(id, "deposits", 5m);
        await _factory.Services.GetRequiredService<ProjectionRunner>().CatchUpAsync(Token);

        var first = await _client.GetFromJsonAsync<StatementResponse>($"/accounts/{id}/statement?pageSize=2", Token);
        var rest = await _client.GetFromJsonAsync<StatementResponse>(
            $"/accounts/{id}/statement?pageSize=2&after={first!.NextAfter}", Token);

        Assert.Equal([("deposit", 100m, 100m), ("withdrawal", -30m, 70m)], first.Lines.Select(l => (l.Kind, l.Amount, l.BalanceAfter)));
        Assert.Equal([("deposit", 5m, 75m)], rest!.Lines.Select(l => (l.Kind, l.Amount, l.BalanceAfter)));
        Assert.Null(rest.NextAfter);
    }

    [Theory]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=201", "pageSize")]
    [InlineData("after=-1", "after")]
    [InlineData("from=2026-10-02T00:00:00Z&to=2026-10-01T00:00:00Z", "to")]
    public async Task A_statement_query_out_of_range_is_400_naming_the_parameter(string query, string parameter)
    {
        var id = await OpenAsync();

        var response = await _client.GetAsync($"/accounts/{id}/statement?{query}", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Token);
        Assert.Contains(parameter, problem!.Errors.Keys);
    }

    [Fact]
    public async Task The_statement_of_an_unknown_account_is_404()
    {
        var response = await _client.GetAsync($"/accounts/{Guid.CreateVersion7()}/statement", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("account.not_found", (await ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task The_history_lists_stored_events_before_the_read_model_catches_up()
    {
        var id = await OpenAsync();
        await PostAmountAsync(id, "deposits", 100m);
        await PostAmountAsync(id, "withdrawals", 30m);

        var first = await _client.GetFromJsonAsync<AccountHistoryResponse>($"/accounts/{id}/history?pageSize=2", Token);
        var rest = await _client.GetFromJsonAsync<AccountHistoryResponse>(
            $"/accounts/{id}/history?pageSize=2&after={first!.NextAfter}", Token);

        Assert.Equal(
            [("AccountOpened", null, "PT50 0002 0123 1234 5678 9015 4 in EUR"), ("MoneyDeposited", 100m, null)],
            first.Events.Select(e => (e.Type, e.Amount, e.Detail)));
        Assert.Equal([(3L, "MoneyWithdrawn", 30m, "EUR")], rest!.Events.Select(e => (e.Version, e.Type, e.Amount, e.Currency)));
        Assert.Null(rest.NextAfter);
    }

    [Theory]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=201", "pageSize")]
    [InlineData("after=-1", "after")]
    public async Task A_history_query_out_of_range_is_400_naming_the_parameter(string query, string parameter)
    {
        var id = await OpenAsync();

        var response = await _client.GetAsync($"/accounts/{id}/history?{query}", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Token);
        Assert.Contains(parameter, problem!.Errors.Keys);
    }

    [Fact]
    public async Task The_history_of_an_unknown_account_is_404()
    {
        var response = await _client.GetAsync($"/accounts/{Guid.CreateVersion7()}/history", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("account.not_found", (await ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task The_account_list_pages_by_iban_with_the_total()
    {
        var netherlands = await OpenAsync("NL91 ABNA 0417 1643 00");
        var belgium = await OpenAsync("BE68 5390 0754 7034");
        var germany = await OpenAsync("DE89 3704 0044 0532 0130 00");
        await _factory.Services.GetRequiredService<ProjectionRunner>().CatchUpAsync(Token);

        var first = await _client.GetFromJsonAsync<AccountListResponse>("/accounts?pageSize=2", Token);
        var second = await _client.GetFromJsonAsync<AccountListResponse>("/accounts?page=2&pageSize=2", Token);

        Assert.Equal([belgium, germany], first!.Accounts.Select(a => a.Id));
        Assert.Equal([netherlands], second!.Accounts.Select(a => a.Id));
        Assert.Equal((3, 2, 2), (second.Total, second.Page, second.PageSize));
    }

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=101", "pageSize")]
    public async Task An_account_list_query_out_of_range_is_400_naming_the_parameter(string query, string parameter)
    {
        var response = await _client.GetAsync($"/accounts?{query}", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Token);
        Assert.Contains(parameter, problem!.Errors.Keys);
    }

    [Fact]
    public async Task Forgetting_personal_data_answers_204_and_the_account_loses_its_iban()
    {
        var id = await OpenAsync();
        await PostAmountAsync(id, "deposits", 12m);
        await _factory.Services.GetRequiredService<ProjectionRunner>().CatchUpAsync(Token);

        var response = await _client.DeleteAsync($"/accounts/{id}/personal-data", Token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var account = await _client.GetFromJsonAsync<AccountResponse>($"/accounts/{id}", Token);
        Assert.Null(account!.Iban);
        Assert.Equal(12m, account.Balance);
    }

    [Fact]
    public async Task Forgetting_an_unknown_account_is_404()
    {
        var response = await _client.DeleteAsync($"/accounts/{Guid.CreateVersion7()}/personal-data", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Only_an_operator_can_forget_personal_data()
    {
        var id = await OpenAsync();
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/accounts/{id}/personal-data");
        request.Headers.Authorization = LedgerApi.Caller(scope: ApiAuthorization.WriteScope);

        var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private async Task<Guid> OpenAsync(string iban = SomeIban)
    {
        var response = await _client.PostAsJsonAsync("/accounts", new OpenAccountRequest(iban, "EUR"), Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountOpenedResponse>(Token))!.Id;
    }

    private static async Task<ProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>(Token))!;
    }

    private Task<HttpResponseMessage> PostAmountAsync(Guid id, string kind, decimal amount) =>
        _client.PostAsJsonAsync($"/accounts/{id}/{kind}", new AmountRequest(amount, "EUR"), Token);
}
