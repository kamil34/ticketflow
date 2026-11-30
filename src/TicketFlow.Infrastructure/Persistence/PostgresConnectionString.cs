using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace TicketFlow.Infrastructure.Persistence;

internal static class PostgresConnectionString
{
    /// <summary>
    /// ConnectionStrings:Postgres with GSS encryption off unless the connection string sets it. Npgsql prefers GSS
    /// by default and probes for the Kerberos library, which the slim runtime images don't have - every process then
    /// logs "libgssapi_krb5.so.2: cannot open shared object file". TicketFlow never uses Kerberos (password + TLS).
    /// </summary>
    public static NpgsqlConnectionStringBuilder From(IConfiguration configuration)
    {
        var raw = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Connection string 'Postgres' is not configured.");
        var builder = new NpgsqlConnectionStringBuilder(raw);

        // NpgsqlConnectionStringBuilder reports every known keyword as present, so look at what was actually written.
        var written = new DbConnectionStringBuilder { ConnectionString = raw };
        if (!written.ContainsKey("Gss Encryption Mode") && !written.ContainsKey("GssEncryptionMode"))
        {
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        return builder;
    }
}
