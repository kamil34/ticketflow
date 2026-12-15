using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditIpRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Still append-only, with one exception: an IP address may be cleared once the entry is 90 days old
            // (AuditEntry.IpRetention). Row by row, so the trigger can see what changes. The age is checked here,
            // in the database, so the app's account can't wipe the address of a recent entry.
            migrationBuilder.Sql("""
                DROP TRIGGER audit_entries_append_only ON audit_entries;

                CREATE TRIGGER audit_entries_append_only BEFORE DELETE OR TRUNCATE ON audit_entries
                    FOR EACH STATEMENT EXECUTE FUNCTION audit_entries_append_only();

                CREATE FUNCTION audit_entries_only_old_ip_cleared() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."IpAddress" IS NOT NULL AND NEW."IpAddress" IS NULL
                        AND to_jsonb(NEW) - 'IpAddress' = to_jsonb(OLD) - 'IpAddress'
                        AND OLD."OccurredAt" < now() - interval '90 days' THEN
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION 'audit_entries is append-only (only the IP address of an entry older than 90 days may be cleared)';
                END;
                $$;

                CREATE TRIGGER audit_entries_only_old_ip_cleared BEFORE UPDATE ON audit_entries
                    FOR EACH ROW EXECUTE FUNCTION audit_entries_only_old_ip_cleared();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER audit_entries_only_old_ip_cleared ON audit_entries;
                DROP FUNCTION audit_entries_only_old_ip_cleared();
                DROP TRIGGER audit_entries_append_only ON audit_entries;
                CREATE TRIGGER audit_entries_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_entries
                    FOR EACH STATEMENT EXECUTE FUNCTION audit_entries_append_only();
                """);
        }
    }
}
