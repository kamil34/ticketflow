using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace TicketFlow.Infrastructure.Persistence;

/// <summary>
/// The account the API and the worker connect with (Database:AppUser:Name / Password). Migrations run as the owner
/// of the schema, which then gives this account only what the app needs: rows, no DDL, and in the audit log only
/// reading, adding and clearing old IP addresses. Runs after every migration, so new tables are covered; running it again changes nothing
/// but the password. Without a configured name it does nothing.
/// </summary>
public sealed class DatabaseAppUser(IConfiguration configuration, ILogger<DatabaseAppUser> logger)
{
    private const int MinPasswordLength = 12;
    private const int ScramIterations = 4096; // PostgreSQL's default

    // Arbitrary, but fixed: two migration jobs at once would fail on "tuple concurrently updated".
    private const long LockKey = 7_482_190_531;

    public async Task ProvisionAsync(CancellationToken cancellationToken = default)
    {
        var name = configuration["Database:AppUser:Name"];
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var password = configuration["Database:AppUser:Password"];
        if (password is null || password.Length < MinPasswordLength || password.Any(c => c is < '!' or > '~'))
        {
            throw new InvalidOperationException(
                $"Database:AppUser:Password must have at least {MinPasswordLength} characters, printable ASCII without spaces.");
        }

        await using var connection = new NpgsqlConnection(PostgresConnectionString.From(configuration).ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteAsync(connection, $"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);

        var exists = await ScalarAsync<bool>(connection, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @name)", name, cancellationToken);
        if (exists)
        {
            await RefusePowerfulRoleAsync(connection, name, cancellationToken);
        }

        // Only the SCRAM verifier is sent, so the password can't end up in a server log.
        var statement = await ScalarAsync<string>(
            connection,
            exists ? "SELECT format('ALTER ROLE %I WITH LOGIN PASSWORD %L', @name, @verifier)" : "SELECT format('CREATE ROLE %I LOGIN PASSWORD %L', @name, @verifier)",
            name, cancellationToken, ScramVerifier(password));
        await ExecuteAsync(connection, statement, cancellationToken);

        var role = await ScalarAsync<string>(connection, "SELECT quote_ident(@name)", name, cancellationToken);
        await ExecuteAsync(connection, $"""
            REVOKE ALL ON ALL TABLES IN SCHEMA public FROM {role};
            REVOKE ALL ON SCHEMA public FROM {role};
            GRANT USAGE ON SCHEMA public TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {role};
            REVOKE ALL ON "__EFMigrationsHistory" FROM {role};
            REVOKE UPDATE, DELETE ON audit_entries FROM {role};
            GRANT UPDATE ("IpAddress") ON audit_entries TO {role};
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Database account {Name} is ready (rows only, append-only audit log)", name);
    }

    /// <summary>Limited grants mean nothing for a superuser, the owner of a table or a member of another role - most likely a typo in the settings.</summary>
    private static async Task RefusePowerfulRoleAsync(NpgsqlConnection connection, string name, CancellationToken cancellationToken)
    {
        var powerful = await ScalarAsync<bool>(connection, """
            SELECT r.rolsuper OR r.rolcreaterole OR r.rolcreatedb OR r.rolreplication OR r.rolbypassrls
                OR r.rolname = current_user
                OR EXISTS (SELECT 1 FROM pg_auth_members m WHERE m.member = r.oid)
                OR EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relowner = r.oid)
            FROM pg_roles r WHERE r.rolname = @name
            """, name, cancellationToken);
        if (powerful)
        {
            throw new InvalidOperationException(
                $"Database:AppUser:Name '{name}' is an account with more rights than the app may have. Use a separate one.");
        }
    }

    /// <summary>What PostgreSQL itself would store for the password (RFC 5803).</summary>
    private static string ScramVerifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.ASCII.GetBytes(password), salt, ScramIterations, HashAlgorithmName.SHA256, 32);
        var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${ScramIterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, string name, CancellationToken cancellationToken, string? verifier = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("name", NpgsqlTypes.NpgsqlDbType.Text, name);
        if (verifier is not null)
        {
            command.Parameters.AddWithValue("verifier", NpgsqlTypes.NpgsqlDbType.Text, verifier);
        }

        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
