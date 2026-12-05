namespace LedgerCore.Application.PersonalData;

/// <summary>
/// One encryption key per data subject. Events can't be changed, so deleting the key
/// is how a subject's personal data in them is forgotten.
/// </summary>
public interface IPersonalDataKeys
{
    /// <summary>Returns the subject's key, creating it on first use.</summary>
    /// <exception cref="PersonalDataForgottenException">The subject's key was deleted.</exception>
    Task<byte[]> GetOrCreateAsync(Guid subjectId, CancellationToken cancellationToken = default);

    /// <summary>Null when the subject never had a key or it was deleted.</summary>
    Task<byte[]?> FindAsync(Guid subjectId, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid subjectId, CancellationToken cancellationToken = default);
}
