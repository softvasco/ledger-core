using System.Security.Cryptography;
using LedgerCore.Application.PersonalData;

namespace LedgerCore.Infrastructure.PersonalData;

/// <summary>Keys in memory, one process only. For tests and local runs.</summary>
public sealed class InMemoryPersonalDataKeys : IPersonalDataKeys
{
    private const int KeySizeInBytes = 32;

    private readonly Dictionary<Guid, byte[]> _keys = [];
    private readonly HashSet<Guid> _forgotten = [];
    private readonly Lock _gate = new();

    public Task<byte[]> GetOrCreateAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // a forgotten subject must not get a fresh key, or new data would be readable again
            if (_forgotten.Contains(subjectId))
            {
                throw PersonalDataForgottenException.For(subjectId);
            }

            if (!_keys.TryGetValue(subjectId, out var key))
            {
                key = RandomNumberGenerator.GetBytes(KeySizeInBytes);
                _keys[subjectId] = key;
            }

            return Task.FromResult(key);
        }
    }

    public Task<byte[]?> FindAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_keys.GetValueOrDefault(subjectId));
        }
    }

    public Task DeleteAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _keys.Remove(subjectId);
            _forgotten.Add(subjectId);
        }

        return Task.CompletedTask;
    }
}
