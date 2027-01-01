namespace LedgerCore.Application.Projections;

/// <summary>A projection whose rows are shared by every instance of the API, so one of them writes at a time.</summary>
public interface ISharedProjection : IProjection
{
    /// <summary>Null when another instance has it. Dispose what it returns to let go.</summary>
    Task<IAsyncDisposable?> TryLockAsync(CancellationToken cancellationToken = default);

    /// <summary>Waits for the instance that has it.</summary>
    Task<IAsyncDisposable> LockAsync(CancellationToken cancellationToken = default);
}
