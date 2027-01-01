using System.Data;
using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.ReadModels;

/// <summary>An application lock on its own connection, so the server lets go of it when the process dies.</summary>
internal sealed class SqlServerSessionLock : IAsyncDisposable
{
    private const int TimedOut = -1;

    private readonly SqlConnection _connection;
    private readonly string _resource;

    private SqlServerSessionLock(SqlConnection connection, string resource)
    {
        _connection = connection;
        _resource = resource;
    }

    /// <summary>Null when someone else has it.</summary>
    public static Task<SqlServerSessionLock?> TryTakeAsync(
        string connectionString, string resource, CancellationToken cancellationToken) =>
        TakeAsync(connectionString, resource, lockTimeout: 0, cancellationToken);

    public static async Task<SqlServerSessionLock> TakeAsync(
        string connectionString, string resource, CancellationToken cancellationToken) =>
        (await TakeAsync(connectionString, resource, lockTimeout: Timeout.Infinite, cancellationToken).ConfigureAwait(false))!;

    public async ValueTask DisposeAsync()
    {
        await using (_connection.ConfigureAwait(false))
        {
            try
            {
                await using var command = new SqlCommand("sp_releaseapplock", _connection)
                {
                    CommandType = CommandType.StoredProcedure,
                };
                command.Parameters.AddWithValue("@Resource", _resource);
                command.Parameters.AddWithValue("@LockOwner", "Session");
                await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is SqlException or InvalidOperationException)
            {
                // the connection broke, and the lock went with it
                SqlConnection.ClearPool(_connection);
            }
        }
    }

    private static async Task<SqlServerSessionLock?> TakeAsync(
        string connectionString, string resource, int lockTimeout, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand("sp_getapplock", connection)
            {
                CommandType = CommandType.StoredProcedure,
                CommandTimeout = lockTimeout == Timeout.Infinite ? 0 : connection.CommandTimeout,
            };
            command.Parameters.AddWithValue("@Resource", resource);
            command.Parameters.AddWithValue("@LockMode", "Exclusive");
            command.Parameters.AddWithValue("@LockOwner", "Session");
            command.Parameters.AddWithValue("@LockTimeout", lockTimeout);
            var result = command.Parameters.Add("@Result", SqlDbType.Int);
            result.Direction = ParameterDirection.ReturnValue;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            switch ((int)result.Value)
            {
                case >= 0:
                    return new SqlServerSessionLock(connection, resource);
                case TimedOut:
                    await connection.DisposeAsync().ConfigureAwait(false);
                    return null;
                default:
                    throw new InvalidOperationException($"sp_getapplock refused '{resource}' with {result.Value}.");
            }
        }
        catch
        {
            // a cancelled wait may still have got the lock, and a pooled connection would keep it
            SqlConnection.ClearPool(connection);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
