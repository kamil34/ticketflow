using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Persistence;
using TicketFlow.Infrastructure.Telemetry;

namespace TicketFlow.Infrastructure.Messaging;

/// <summary>
/// Base class for queue consumers. Handles topology, manual acks, short in-process retries for transient
/// failures, immediate dead-lettering of poison messages and inbox-based deduplication.
/// </summary>
public abstract class RabbitMqConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger logger) : BackgroundService
{
    private const int MaxAttempts = 3;

    /// <summary>Durable queue name, must be declared in <see cref="RabbitMqTopology"/>. Ignored when <see cref="PerInstanceQueue"/> is true.</summary>
    protected abstract string QueueName { get; }

    /// <summary>Bindings for the per-instance queue. Durable queues take their bindings from <see cref="RabbitMqTopology"/>.</summary>
    protected virtual IReadOnlyCollection<string> RoutingKeys => [];

    /// <summary>
    /// True = temporary, exclusive queue per process. Every replica gets every message (fan-out),
    /// which is what real-time push to WebSocket clients connected to different replicas needs.
    /// </summary>
    protected virtual bool PerInstanceQueue => false;

    /// <summary>Deduplicate by message id. Off for idempotent, fire-and-forget consumers (e.g. UI notifications).</summary>
    protected virtual bool UseInbox => true;

    protected virtual ushort PrefetchCount => 10;

    protected abstract Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilChannelClosesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A consumer loop must survive any failure and reconnect.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Consumer {Consumer} failed, reconnecting in 5s", GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task ConsumeUntilChannelClosesAsync(CancellationToken stoppingToken)
    {
        var conn = await connection.GetAsync(stoppingToken);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(0, PrefetchCount, global: false, stoppingToken);

        var queue = await DeclareTopologyAsync(channel, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => OnMessageAsync(channel, queue, delivery, stoppingToken);

        // Network failures (initiator = Library) are healed by the client's automatic recovery, which also
        // re-registers this consumer. We only rebuild the channel ourselves when the broker closed it (Peer).
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, args) =>
        {
            if (args.Initiator == ShutdownInitiator.Peer)
            {
                logger.LogWarning("Channel closed by broker: {Reason}", args.ReplyText);
                closed.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation("Consumer {Consumer} listening on {Queue}", GetType().Name, queue);

        await closed.Task.WaitAsync(stoppingToken);
    }

    private async Task<string> DeclareTopologyAsync(IChannel channel, CancellationToken ct)
    {
        await RabbitMqTopology.DeclareAsync(channel, ct);

        if (!PerInstanceQueue)
        {
            return RabbitMqTopology.DurableQueues.ContainsKey(QueueName)
                ? QueueName
                : throw new InvalidOperationException($"Queue '{QueueName}' is not declared in {nameof(RabbitMqTopology)}.");
        }

        var declared = await channel.QueueDeclareAsync(
            queue: string.Empty, durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);
        foreach (var routingKey in RoutingKeys)
        {
            await channel.QueueBindAsync(declared.QueueName, MessageTopology.EventsExchange, routingKey, cancellationToken: ct);
        }

        return declared.QueueName;
    }

    private async Task OnMessageAsync(IChannel channel, string queue, BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        // Continues the producer's trace; handler work (SQL, new outbox rows) becomes children of this span.
        using var activity = MessagingTelemetry.StartProcess(
            queue, delivery.RoutingKey, delivery.BasicProperties.MessageId, delivery.BasicProperties.Headers);

        var type = MessageTopology.TypeFor(delivery.RoutingKey);
        var message = type is null ? null : MessageSerializer.TryDeserialize(delivery.Body.Span, type);
        if (message is null)
        {
            logger.LogError("Unknown or malformed message with routing key {RoutingKey}, dead-lettering", delivery.RoutingKey);
            activity?.SetStatus(ActivityStatusCode.Error, "Unknown or malformed message");
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["MessageId"] = message.Id,
            ["RoutingKey"] = delivery.RoutingKey,
        });

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                Exception? failure;
                try
                {
                    await ProcessAsync(message, ct);
                    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
                    return;
                }
                catch (PoisonMessageException ex)
                {
                    logger.LogError(ex, "Poison message, dead-lettering without retry");
                    activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failure = ex;
                    activity?.AddException(ex, new TagList { { "attempt", attempt } });
                }

                if (attempt >= MaxAttempts)
                {
                    logger.LogError(failure, "Handling failed after {Max} attempts, dead-lettering", MaxAttempts);
                    activity?.SetStatus(ActivityStatusCode.Error, failure.Message);
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
                    return;
                }

                // Short in-process backoff for transient faults (DB failover, deadlock). Longer outages are
                // better handled by a delayed-retry queue (TTL + DLX) - a possible next step.
                logger.LogWarning(failure, "Handling failed (attempt {Attempt}/{Max}), retrying", attempt, MaxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt)), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down: leave the message unacked, the broker redelivers it to the next consumer.
        }
    }

    private async Task ProcessAsync(IntegrationEvent message, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        if (!UseInbox)
        {
            await HandleAsync(message, scope.ServiceProvider, ct);
            return;
        }

        var consumerName = GetType().Name;
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();

        // Handler changes and the inbox row commit atomically (same scoped DbContext, same transaction).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        if (await db.ProcessedMessages.AnyAsync(m => m.MessageId == message.Id && m.Consumer == consumerName, ct))
        {
            logger.LogInformation("Message already processed by {Consumer}, skipping", consumerName);
            return;
        }

        await HandleAsync(message, scope.ServiceProvider, ct);

        db.ProcessedMessages.Add(new ProcessedMessage { MessageId = message.Id, Consumer = consumerName, ProcessedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
