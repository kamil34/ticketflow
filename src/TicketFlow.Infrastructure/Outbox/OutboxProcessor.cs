using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client.Exceptions;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Persistence;
using TicketFlow.Infrastructure.Telemetry;

namespace TicketFlow.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";
    public int BatchSize { get; set; } = 50;

    /// <summary>
    /// Fallback poll. With <see cref="ListenForNotifications"/> new rows wake the relay right away, so this only
    /// matters when a notification is lost (listener reconnecting) or when notifications are turned off.
    /// </summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(5);

    public int MaxAttempts { get; set; } = 10;

    /// <summary>Wake the relay with PostgreSQL LISTEN/NOTIFY. Turn off behind PgBouncer in transaction mode (and lower the polling interval).</summary>
    public bool ListenForNotifications { get; set; } = true;
}

public sealed class OutboxProcessor(
    TicketFlowDbContext db,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<OutboxProcessor> logger)
{
    /// <summary>
    /// Claims a batch with FOR UPDATE SKIP LOCKED, so several worker replicas can relay in parallel
    /// without publishing the same row concurrently. Guarantees: at-least-once delivery (consumers deduplicate
    /// via the inbox), NO global ordering across replicas - consumers must not rely on message order.
    /// Row locks are held while publishing; acceptable for small batches, revisit if batches grow.
    /// </summary>
    public async Task<int> ProcessBatchAsync(OutboxOptions options, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var messages = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE "ProcessedAt" IS NULL AND "Attempts" < {options.MaxAttempts}
                ORDER BY "OccurredAt"
                LIMIT {options.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        var published = 0;
#pragma warning disable CA1031 // any publish failure is recorded on the row and retried later
        foreach (var message in messages)
        {
            // Continues the trace of the request that wrote the row; the span context goes out in AMQP headers.
            using var activity = MessagingTelemetry.StartPublish(message.RoutingKey, message.Id, message.TraceParent, message.TraceState);
            try
            {
                var headers = MessagingTelemetry.CreatePublishHeaders(activity, message.TraceParent, message.TraceState);
                await publisher.PublishAsync(message.RoutingKey, message.Id, Encoding.UTF8.GetBytes(message.Payload), headers, cancellationToken);
                message.ProcessedAt = clock.GetUtcNow();
                BusinessMetrics.RecordPublished(message.OccurredAt, message.ProcessedAt.Value);
                published++;
            }
            catch (OperationCanceledException)
            {
                break; // shutting down - still persist what was already published (below)
            }
            catch (Exception ex) when (IsBrokerUnavailable(ex))
            {
                // Not this message's fault: counting it as an attempt would make a short broker restart
                // permanently give up on messages (e.g. a paid reservation that never gets its tickets).
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                logger.LogWarning(ex, "RabbitMQ unavailable, outbox relay will retry on the next tick");
                break;
            }
            catch (Exception ex)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                message.Attempts++;
                message.LastError = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                if (message.Attempts >= options.MaxAttempts)
                {
                    logger.LogError(ex, "Outbox message {MessageId} ({RoutingKey}) gave up after {Attempts} attempts - needs manual action",
                        message.Id, message.RoutingKey, message.Attempts);
                }
                else
                {
                    logger.LogWarning(ex, "Failed to publish outbox message {MessageId} ({RoutingKey}), attempt {Attempt}",
                        message.Id, message.RoutingKey, message.Attempts);
                }

                break; // broker is probably down - don't hammer it with the rest of the batch
            }
        }

#pragma warning restore CA1031

        // CancellationToken.None on purpose: messages already published must be marked as processed,
        // otherwise a shutdown in the middle of a batch would roll back and publish them again.
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return published;
    }

    /// <summary>Connection/channel level failures - the broker is down or restarting, any message would fail the same way.</summary>
    private static bool IsBrokerUnavailable(Exception ex) =>
        ex is AlreadyClosedException or BrokerUnreachableException or ConnectFailureException;
}
