using Microsoft.Extensions.Configuration;
using Npgsql;

namespace TicketFlow.Infrastructure.Persistence;

/// <summary>
/// Cluster-wide "only one of us does this right now" for background jobs running in several worker replicas.
/// A PostgreSQL session-level advisory lock held on its own unpooled connection: closing the connection (disposing
/// the lease) releases it, and so does a crashed process, because its session ends.
/// </summary>
public sealed class PostgresAdvisoryLock(IConfiguration configuration)
{
    /// <summary>Tries to take the lock without waiting.</summary>
    /// <returns>A lease to dispose when done, or null when another process holds the lock.</returns>
    public async Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken cancellationToken)
    {
        var builder = PostgresConnectionString.From(configuration);
        builder.Pooling = false; // a pooled connection would go back to the pool still holding the lock
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtext(@name))", connection);
            command.Parameters.AddWithValue("name", name);
            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                return connection;
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }
}
