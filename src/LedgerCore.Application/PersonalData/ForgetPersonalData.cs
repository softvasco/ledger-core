using LedgerCore.Application.Accounts;
using LedgerCore.Application.Commands;
using LedgerCore.Domain.Abstractions;
using LedgerCore.Domain.Accounts;

namespace LedgerCore.Application.PersonalData;

/// <summary>Erases an account's personal data; its balance and history stay (ADR-0020).</summary>
public sealed record ForgetPersonalData(AccountId AccountId) : ICommand<Result>;

/// <summary>A read model that keeps a copy of an account's personal data in plain text.</summary>
public interface IAccountPersonalDataCopy
{
    Task ForgetAsync(AccountId id, CancellationToken cancellationToken = default);
}

public sealed class ForgetPersonalDataHandler(
    AccountRepository accounts,
    IPersonalDataKeys keys,
    IEnumerable<IAccountPersonalDataCopy> copies)
    : ICommandHandler<ForgetPersonalData, Result>
{
    public async Task<Result> HandleAsync(ForgetPersonalData command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (await accounts.LoadAsync(command.AccountId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure(AccountErrors.NotFound(command.AccountId));
        }

        // the key goes first: if a copy fails after it, sending the command again finishes the job
        await keys.DeleteAsync(command.AccountId.Value, cancellationToken).ConfigureAwait(false);
        foreach (var copy in copies)
        {
            await copy.ForgetAsync(command.AccountId, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
