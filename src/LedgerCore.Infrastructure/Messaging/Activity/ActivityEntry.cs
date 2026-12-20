namespace LedgerCore.Infrastructure.Messaging.Activity;

public enum ActivityKind
{
    Opened,
    Debited,
    Credited,
}

/// <summary>One line in an account's activity feed; Amount is null for lines that move no money.</summary>
public sealed record ActivityEntry(Guid AccountId, ActivityKind Kind, decimal? Amount, string Currency, DateTimeOffset OccurredAt);
