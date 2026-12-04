using LedgerCore.Api.Idempotency;
using LedgerCore.Api.Problems;
using LedgerCore.Api.RateLimiting;
using LedgerCore.Api.Security;
using LedgerCore.Application.Accounts;
using LedgerCore.Application.Commands;
using LedgerCore.Application.PersonalData;
using LedgerCore.Application.Queries;
using LedgerCore.Domain.Abstractions;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Monetary;
using Microsoft.AspNetCore.Http.HttpResults;

namespace LedgerCore.Api.Accounts;

internal static class AccountEndpoints
{
    private const string GetAccountRoute = "GetAccount";

    public static IEndpointRouteBuilder MapAccounts(this IEndpointRouteBuilder routes)
    {
        var accounts = routes.MapGroup("/accounts").WithTags("Accounts").WithIdempotencyKeys().WithClientRateLimit().RequireRead();
        accounts.MapPost("/", OpenAsync)
            .RequireWrite()
            .WithName("OpenAccount")
            .WithSummary("Open an account in one currency")
            .ProducesProblem(StatusCodes.Status409Conflict);

        accounts.MapGet("/", ListAsync)
            .WithName("ListAccounts")
            .WithSummary("List accounts ordered by IBAN, a numbered page at a time, with the total")
            .ProducesValidationProblem();

        // a malformed id fails route binding, which answers 400 before the handler runs
        accounts.MapGet("/{id}", GetAsync)
            .WithName(GetAccountRoute)
            .WithSummary("Read an account's balance and status")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        accounts.MapGet("/{id}/statement", GetStatementAsync)
            .WithName("GetStatement")
            .WithSummary("Read an account's deposits and withdrawals, oldest first, a page at a time")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        accounts.MapGet("/{id}/history", GetHistoryAsync)
            .WithName("GetAccountHistory")
            .WithSummary("Read every event stored for an account, oldest first, a page at a time")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        accounts.MapPost("/{id}/deposits", DepositAsync)
            .RequireWrite()
            .WithName("Deposit")
            .WithSummary("Credit an account")
            .ProducesCommandProblems();

        accounts.MapPost("/{id}/withdrawals", WithdrawAsync)
            .RequireWrite()
            .WithName("Withdraw")
            .WithSummary("Debit an account")
            .ProducesCommandProblems();

        // an erasure request is handled by a person, so no service scope grants it
        accounts.MapDelete("/{id}/personal-data", ForgetPersonalDataAsync)
            .RequireOperator()
            .WithName("ForgetPersonalData")
            .WithSummary("Erase an account's IBAN for good; its balance and history stay")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    // the statuses DomainProblems can pick for a refused command, plus the concurrency conflict
    private static RouteHandlerBuilder ProducesCommandProblems(this RouteHandlerBuilder endpoint) =>
        endpoint
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    private static async Task<Results<CreatedAtRoute<AccountOpenedResponse>, ValidationProblem>> OpenAsync(
        OpenAccountRequest request, ICommandDispatcher commands, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Iban.TryParse(request.Iban, out var iban))
        {
            errors["iban"] = ["Not a valid IBAN."];
        }

        if (!Currency.TryFromCode(request.Currency, out var currency))
        {
            errors["currency"] = ["Not a supported ISO 4217 currency code."];
        }

        if (iban is null || currency is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var id = (await commands.DispatchAsync(new OpenAccount(iban, currency), cancellationToken)).Value.Value;
        return TypedResults.CreatedAtRoute(new AccountOpenedResponse(id), GetAccountRoute, new { id });
    }

    // the read model catches up in the background, so a GET right after opening can still be a 404
    private static async Task<Results<Ok<AccountResponse>, ProblemHttpResult>> GetAsync(
        AccountId id, IQueryDispatcher queries, CancellationToken cancellationToken)
    {
        var summary = await queries.DispatchAsync(new GetAccount(id), cancellationToken);
        return summary is null ? AccountErrors.NotFound(id).ToProblem() : TypedResults.Ok(AccountResponse.From(summary));
    }

    private static async Task<Results<Ok<AccountListResponse>, ValidationProblem>> ListAsync(
        IQueryDispatcher queries,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = ListAccounts.DefaultPageSize)
    {
        var errors = new Dictionary<string, string[]>();
        if (page < 1)
        {
            errors["page"] = ["Pages start at 1."];
        }

        if (pageSize is < 1 or > ListAccounts.MaxPageSize)
        {
            errors["pageSize"] = [$"Between 1 and {ListAccounts.MaxPageSize}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var accounts = await queries.DispatchAsync(new ListAccounts(page, pageSize), cancellationToken);
        return TypedResults.Ok(AccountListResponse.From(accounts));
    }

    private static async Task<Results<Ok<StatementResponse>, ValidationProblem, ProblemHttpResult>> GetStatementAsync(
        AccountId id,
        IQueryDispatcher queries,
        CancellationToken cancellationToken,
        long after = 0,
        int pageSize = GetStatement.DefaultPageSize,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null)
    {
        var errors = new Dictionary<string, string[]>();
        if (after < 0)
        {
            errors["after"] = ["Use the nextAfter value from the previous page, or leave it out."];
        }

        if (pageSize is < 1 or > GetStatement.MaxPageSize)
        {
            errors["pageSize"] = [$"Between 1 and {GetStatement.MaxPageSize}."];
        }

        if (from >= to)
        {
            errors["to"] = ["Must be later than from."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var page = await queries.DispatchAsync(new GetStatement(id, after, pageSize, from, to), cancellationToken);
        return page is null ? AccountErrors.NotFound(id).ToProblem() : TypedResults.Ok(StatementResponse.From(page));
    }

    private static async Task<Results<Ok<AccountHistoryResponse>, ValidationProblem, ProblemHttpResult>> GetHistoryAsync(
        AccountId id,
        IQueryDispatcher queries,
        CancellationToken cancellationToken,
        long after = 0,
        int pageSize = GetAccountHistory.DefaultPageSize)
    {
        var errors = new Dictionary<string, string[]>();
        if (after < 0)
        {
            errors["after"] = ["Use the nextAfter value from the previous page, or leave it out."];
        }

        if (pageSize is < 1 or > GetAccountHistory.MaxPageSize)
        {
            errors["pageSize"] = [$"Between 1 and {GetAccountHistory.MaxPageSize}."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var page = await queries.DispatchAsync(new GetAccountHistory(id, after, pageSize), cancellationToken);
        return page is null ? AccountErrors.NotFound(id).ToProblem() : TypedResults.Ok(AccountHistoryResponse.From(page));
    }

    private static async Task<Results<Ok<BalanceResponse>, ValidationProblem, ProblemHttpResult>> DepositAsync(
        AccountId id, AmountRequest request, ICommandDispatcher commands, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (AmountBinding.ReadAmount(request.Amount, request.Currency, errors) is not { } amount)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return Answer(await commands.DispatchAsync(new Deposit(id, amount), cancellationToken));
    }

    private static async Task<Results<Ok<BalanceResponse>, ValidationProblem, ProblemHttpResult>> WithdrawAsync(
        AccountId id, AmountRequest request, ICommandDispatcher commands, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (AmountBinding.ReadAmount(request.Amount, request.Currency, errors) is not { } amount)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return Answer(await commands.DispatchAsync(new Withdraw(id, amount), cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> ForgetPersonalDataAsync(
        AccountId id, ICommandDispatcher commands, CancellationToken cancellationToken)
    {
        var result = await commands.DispatchAsync(new ForgetPersonalData(id), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    private static Results<Ok<BalanceResponse>, ValidationProblem, ProblemHttpResult> Answer(Result<Money> result)
    {
        return result.IsSuccess ? TypedResults.Ok(BalanceResponse.From(result.Value)) : result.Error.ToProblem();
    }
}
