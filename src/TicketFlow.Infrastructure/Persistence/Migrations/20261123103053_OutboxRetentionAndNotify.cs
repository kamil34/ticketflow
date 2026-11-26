using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxRetentionAndNotify : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_ProcessedAt",
                table: "outbox_messages",
                column: "ProcessedAt",
                filter: "\"ProcessedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_inbox_processed_messages_ProcessedAt",
                table: "inbox_processed_messages",
                column: "ProcessedAt");

            // Wakes the outbox relay (OutboxNotificationListener, channel "outbox_messages"). FOR EACH STATEMENT:
            // one NOTIFY per insert statement, and PostgreSQL folds identical notifications of a transaction into one
            // and delivers it on commit.
            migrationBuilder.Sql("""
                CREATE FUNCTION notify_outbox_messages() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM pg_notify('outbox_messages', '');
                    RETURN NULL;
                END;
                $$;

                CREATE TRIGGER outbox_messages_notify
                    AFTER INSERT ON outbox_messages
                    FOR EACH STATEMENT EXECUTE FUNCTION notify_outbox_messages();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER outbox_messages_notify ON outbox_messages;
                DROP FUNCTION notify_outbox_messages();
                """);

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_ProcessedAt",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_inbox_processed_messages_ProcessedAt",
                table: "inbox_processed_messages");
        }
    }
}
