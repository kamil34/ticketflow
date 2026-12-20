using Microsoft.EntityFrameworkCore;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.Infrastructure.Outbox;

public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Relayed outbox rows are kept this long (for debugging), then deleted.</summary>
    public TimeSpan OutboxRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Inbox rows deduplicate redeliveries, so they must outlive any realistic redelivery - including a message
    /// moved back from a dead-letter queue by hand days later. Deleting one too early lets a duplicate through.
    /// </summary>
    public TimeSpan InboxRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// Tokens of a session that can't be refreshed any more, with its addresses and devices. Kept for a while to
    /// look into a reported break-in.
    /// </summary>
    public TimeSpan SessionRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Rows per DELETE statement: keeps each transaction (and its locks / WAL burst) small.</summary>
    public int BatchSize { get; set; } = 5000;
}

/// <summary>
/// Keeps outbox_messages, inbox_processed_messages, idempotency_keys, login_attempts and refresh_tokens from growing
/// forever, and clears IP addresses of audit entries older than <see cref="Domain.Audit.AuditEntry.IpRetention"/>.
/// Outbox rows that were never relayed (including the ones that gave up after MaxAttempts and need manual action)
/// are never deleted.
/// Safe with several worker replicas: concurrent deletes of the same rows just find less to delete.
/// </summary>
public sealed class MessageRetention(TicketFlowDbContext db, TimeProvider clock)
{
    public async Task<(int Outbox, int Inbox, int RefreshTokens)> PurgeAsync(RetentionOptions options, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var outboxCutoff = now - options.OutboxRetention;
        var inboxCutoff = now - options.InboxRetention;
        var batch = options.BatchSize;

        var outbox = await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM outbox_messages WHERE "Id" IN (
                    SELECT "Id" FROM outbox_messages WHERE "ProcessedAt" < {outboxCutoff} LIMIT {batch})
                """, cancellationToken),
            batch);

        var inbox = await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM inbox_processed_messages WHERE ("MessageId", "Consumer") IN (
                    SELECT "MessageId", "Consumer" FROM inbox_processed_messages WHERE "ProcessedAt" < {inboxCutoff} LIMIT {batch})
                """, cancellationToken),
            batch);

        // Idempotency keys are only promised for 24 hours.
        var keysCutoff = now - Idempotency.IdempotencyStore.KeyLifetime;
        await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM idempotency_keys WHERE ("UserId", "Key") IN (
                    SELECT "UserId", "Key" FROM idempotency_keys WHERE "CreatedAt" < {keysCutoff} LIMIT {batch})
                """, cancellationToken),
            batch);

        var attemptsCutoff = now - Auth.LoginThrottleOptions.MaxWindow;
        await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM login_attempts WHERE "EmailHash" IN (
                    SELECT "EmailHash" FROM login_attempts WHERE "WindowStartedAt" < {attemptsCutoff} LIMIT {batch})
                """, cancellationToken),
            batch);

        // Old IP addresses in the audit log; the database itself refuses it for younger entries.
        var auditCutoff = now - Domain.Audit.AuditEntry.IpRetention;
        await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE audit_entries SET "IpAddress" = NULL WHERE "Id" IN (
                    SELECT "Id" FROM audit_entries WHERE "OccurredAt" < {auditCutoff} AND "IpAddress" IS NOT NULL LIMIT {batch})
                """, cancellationToken),
            batch);

        // Only whole families: the age limit of a live session is counted from its first, long expired token.
        var sessionCutoff = now - options.SessionRetention;
        var refreshTokens = await DeleteInBatchesAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM refresh_tokens WHERE "Id" IN (
                    SELECT old."Id" FROM refresh_tokens old
                    WHERE old."ExpiresAt" < {sessionCutoff} AND NOT EXISTS (
                        SELECT 1 FROM refresh_tokens newer
                        WHERE newer."FamilyId" = old."FamilyId" AND newer."ExpiresAt" >= {sessionCutoff})
                    LIMIT {batch})
                """, cancellationToken),
            batch);

        return (outbox, inbox, refreshTokens);
    }

    private static async Task<int> DeleteInBatchesAsync(Func<Task<int>> deleteBatch, int batchSize)
    {
        var total = 0;
        int deleted;
        do
        {
            deleted = await deleteBatch();
            total += deleted;
        }
        while (deleted == batchSize);

        return total;
    }
}
