extern alias worker;

using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Persistence;
using worker::TicketFlow.Worker.Consumers;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests.Messaging;

/// <summary>
/// End-to-end through a real broker: outbox relay -> RabbitMQ (topology, DLX) -> Worker consumer -> inbox + tickets.
/// Tests in one class run sequentially, so each test owns the broker while it runs.
/// </summary>
public class MessagingTests(MessagingFixture fixture) : IClassFixture<MessagingFixture>
{
    private const string IssuanceDlq = RabbitMqTopology.TicketIssuanceQueue + ".dlq";
    private const string ConsumerName = nameof(TicketIssuanceConsumer);

    [Fact]
    public async Task ConfirmedReservation_RelayedThroughBroker_IsTurnedIntoTicketsByWorkerConsumer()
    {
        var reservation = await fixture.CreateConfirmedReservationAsync(seats: 3);
        var logger = new CapturingLogger<TicketIssuanceConsumer>();
        await using (await fixture.StartTicketIssuanceConsumerAsync(logger))
        {
            Assert.True(await fixture.RelayOutboxAsync() >= 2); // ReservationCreated + ReservationConfirmed

            await Eventually.UntilAsync(
                async () => await CountTicketsAsync(reservation.Id) == 3, "the consumer issued 3 tickets");
        }

        var messageId = await fixture.WithDbAsync(db => ConfirmedMessageIdAsync(db, reservation.Id));
        var (issuedAt, inboxRows, ticketsIssuedEvents) = await fixture.WithDbAsync(async db => (
            (await db.Reservations.SingleAsync(r => r.Id == reservation.Id, Ct)).TicketsIssuedAt,
            await db.ProcessedMessages.CountAsync(m => m.Consumer == ConsumerName && m.MessageId == messageId, Ct),
            await CountOutboxAsync(db, MessageTopology.RoutingKeyFor<TicketsIssuedV1>(), reservation.Id)));
        Assert.NotNull(issuedAt);
        Assert.Equal(1, inboxRows);
        Assert.Equal(1, ticketsIssuedEvents);

        // The chain continues: TicketsIssued is relayed in turn and lands in the (not yet consumed) e-mail queue.
        await fixture.RelayOutboxAsync();
        using var channel = await fixture.OpenChannelAsync();
        await Eventually.UntilAsync(
            async () => await FindAsync(channel, RabbitMqTopology.TicketEmailQueue, body => body.Contains(reservation.Id.ToString(), StringComparison.Ordinal)),
            "TicketsIssuedV1 for the reservation reached the e-mail queue");
    }

    [Fact]
    public async Task SameMessageDeliveredTwice_IssuesTicketsOnce_AndWritesOneInboxRow()
    {
        var reservation = await fixture.CreateConfirmedReservationAsync(seats: 2);
        await fixture.RelayOutboxAsync();

        // Simulate the relay crashing after the broker confirmed but before the row was marked processed:
        // the very same outbox row (same message id) is published a second time.
        var messageId = await fixture.WithDbAsync(db => ConfirmedMessageIdAsync(db, reservation.Id));
        await fixture.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.Id == messageId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcessedAt, (DateTimeOffset?)null), Ct));
        Assert.Equal(1, await fixture.RelayOutboxAsync());

        var logger = new CapturingLogger<TicketIssuanceConsumer>();
        await using (await fixture.StartTicketIssuanceConsumerAsync(logger))
        {
            await Eventually.UntilAsync(
                () => logger.Contains(LogLevel.Information, "already processed"), "the duplicate delivery was skipped by the inbox");
        }

        var (tickets, inboxRows, ticketsIssuedEvents) = await fixture.WithDbAsync(async db => (
            await db.Tickets.CountAsync(t => t.ReservationId == reservation.Id, Ct),
            await db.ProcessedMessages.CountAsync(m => m.MessageId == messageId, Ct),
            await CountOutboxAsync(db, MessageTopology.RoutingKeyFor<TicketsIssuedV1>(), reservation.Id)));
        Assert.Equal(2, tickets);
        Assert.Equal(1, inboxRows);
        Assert.Equal(1, ticketsIssuedEvents);
    }

    [Fact]
    public async Task ConfirmationForUnknownReservation_IsDeadLetteredImmediately_WithoutRetries()
    {
        using var channel = await fixture.OpenChannelAsync();
        await RabbitMqTopology.DeclareAsync(channel, Ct);
        await channel.QueuePurgeAsync(IssuanceDlq, Ct);

        var poison = new ReservationConfirmedV1(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], 50m)
        {
            OccurredAt = DateTimeOffset.UtcNow,
        };
        await fixture.Services.GetRequiredService<IMessagePublisher>().PublishAsync(
            MessageTopology.RoutingKeyFor<ReservationConfirmedV1>(), poison.Id, Encoding.UTF8.GetBytes(MessageSerializer.Serialize(poison)), headers: null, Ct);

        var logger = new CapturingLogger<TicketIssuanceConsumer>();
        BasicGetResult deadLettered;
        await using (await fixture.StartTicketIssuanceConsumerAsync(logger))
        {
            deadLettered = await Eventually.UntilAsync(
                () => GetAsync(channel, IssuanceDlq), "the poison message reached the DLQ", TimeSpan.FromSeconds(10));
        }

        Assert.Equal(poison.Id.ToString(), deadLettered.BasicProperties.MessageId);
        Assert.True(deadLettered.BasicProperties.Headers?.ContainsKey("x-death")); // dead-lettered by the broker via the DLX
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Poison message", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("retrying", StringComparison.Ordinal));
        Assert.Equal(0u, await channel.MessageCountAsync(RabbitMqTopology.TicketIssuanceQueue, Ct));
        Assert.Equal(0, await fixture.WithDbAsync(db => db.ProcessedMessages.CountAsync(m => m.MessageId == poison.Id, Ct)));
    }

    [Fact]
    public async Task MessageWithBrokenJson_IsDeadLettered_InsteadOfBlockingTheConsumer()
    {
        using var channel = await fixture.OpenChannelAsync();
        await RabbitMqTopology.DeclareAsync(channel, Ct);
        await channel.QueuePurgeAsync(IssuanceDlq, Ct);

        var messageId = Guid.NewGuid();
        await fixture.Services.GetRequiredService<IMessagePublisher>().PublishAsync(
            MessageTopology.RoutingKeyFor<ReservationConfirmedV1>(), messageId, Encoding.UTF8.GetBytes("{ not json"), headers: null, Ct);

        var logger = new CapturingLogger<TicketIssuanceConsumer>();
        BasicGetResult deadLettered;
        await using (await fixture.StartTicketIssuanceConsumerAsync(logger))
        {
            deadLettered = await Eventually.UntilAsync(
                () => GetAsync(channel, IssuanceDlq), "the malformed message reached the DLQ", TimeSpan.FromSeconds(10));
        }

        Assert.Equal(messageId.ToString(), deadLettered.BasicProperties.MessageId);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("malformed", StringComparison.Ordinal));
        Assert.Equal(0u, await channel.MessageCountAsync(RabbitMqTopology.TicketIssuanceQueue, Ct));
    }

    [Fact]
    public async Task HandlerFailingForAWhile_GetsADelayedRetry_AndTheMessageIsHandled()
    {
        using var channel = await fixture.OpenChannelAsync();
        await PurgeTicketEmailQueuesAsync(channel);
        var message = new TicketsIssuedV1(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2) { OccurredAt = DateTimeOffset.UtcNow };
        var logger = new CapturingLogger<FlakyConsumer>();

        // All quick in-process attempts of the first delivery fail (say the SMTP server is restarting).
        var consumer = ActivatorUtilities.CreateInstance<FlakyConsumer>(fixture.Services, (ILogger<FlakyConsumer>)logger, 3);
        await consumer.StartAsync(Ct);
        try
        {
            await PublishAsync(message);
            await Eventually.UntilAsync(() => consumer.Handled.Contains(message.Id), "the message was handled after a delayed retry");
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
            consumer.Dispose();
        }

        Assert.Equal(4, consumer.Calls); // 3 failed attempts, then the retried delivery succeeds
        Assert.Equal(typeof(TicketsIssuedV1), consumer.HandledTypes.Single()); // type found via the original routing key
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("delayed retry 1/2", StringComparison.Ordinal));
        Assert.Equal(0u, await channel.MessageCountAsync(TicketEmailDlq, Ct));
    }

    [Fact]
    public async Task HandlerThatKeepsFailing_GoesThroughEveryRetryTier_ThenToTheDlq()
    {
        using var channel = await fixture.OpenChannelAsync();
        await PurgeTicketEmailQueuesAsync(channel);
        var message = new TicketsIssuedV1(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1) { OccurredAt = DateTimeOffset.UtcNow };
        var logger = new CapturingLogger<FlakyConsumer>();

        var consumer = ActivatorUtilities.CreateInstance<FlakyConsumer>(fixture.Services, (ILogger<FlakyConsumer>)logger, int.MaxValue);
        await consumer.StartAsync(Ct);
        BasicGetResult deadLettered;
        try
        {
            await PublishAsync(message);
            deadLettered = await Eventually.UntilAsync(
                () => GetAsync(channel, TicketEmailDlq), "the message reached the DLQ after all retry tiers", TimeSpan.FromSeconds(30));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
            consumer.Dispose();
        }

        Assert.Equal(message.Id.ToString(), deadLettered.BasicProperties.MessageId);
        Assert.Equal(MessagingFixture.RetryDelays.Count, MessageRetryHeaders.ReadAttempt(deadLettered.BasicProperties));
        Assert.Equal(3 * (MessagingFixture.RetryDelays.Count + 1), consumer.Calls); // 3 quick attempts per delivery
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("dead-lettering", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MessagePublishedBeforeAnyConsumerStarted_WaitsInDurableQueue_AndIsProcessedLater()
    {
        // Start from a broker without the consumer queue, as on a fresh deployment where the API starts first.
        using (var admin = await fixture.OpenChannelAsync())
        {
            await admin.QueueDeleteAsync(RabbitMqTopology.TicketIssuanceQueue, ifUnused: false, ifEmpty: false, cancellationToken: Ct);
        }

        using (var probe = await fixture.OpenChannelAsync())
        {
            await Assert.ThrowsAsync<OperationInterruptedException>(
                () => probe.QueueDeclarePassiveAsync(RabbitMqTopology.TicketIssuanceQueue, Ct));
        }

        var reservation = await fixture.CreateConfirmedReservationAsync(seats: 1);
        await using (var publisher = fixture.CreateFreshPublisher())
        {
            await fixture.RelayOutboxAsync(publisher);
        }

        // The publisher declared the full topology, so the message was routed to the durable queue, not dropped.
        using var channel = await fixture.OpenChannelAsync();
        Assert.Equal(1u, await channel.MessageCountAsync(RabbitMqTopology.TicketIssuanceQueue, Ct));

        await using (await fixture.StartTicketIssuanceConsumerAsync(new CapturingLogger<TicketIssuanceConsumer>()))
        {
            await Eventually.UntilAsync(
                async () => await CountTicketsAsync(reservation.Id) == 1, "the late-starting consumer issued the ticket");
        }
    }

    private const string TicketEmailDlq = RabbitMqTopology.TicketEmailQueue + ".dlq";

    private static async Task PurgeTicketEmailQueuesAsync(IChannel channel)
    {
        await RabbitMqTopology.DeclareAsync(channel, Ct, MessagingFixture.RetryDelays);
        await channel.QueuePurgeAsync(RabbitMqTopology.TicketEmailQueue, Ct); // leftovers of other tests
        await channel.QueuePurgeAsync(TicketEmailDlq, Ct);
    }

    private Task PublishAsync(IntegrationEvent message) =>
        fixture.Services.GetRequiredService<IMessagePublisher>().PublishAsync(
            MessageTopology.RoutingKeyFor(message.GetType()), message.Id, Encoding.UTF8.GetBytes(MessageSerializer.Serialize(message)), headers: null, Ct);

    private Task<int> CountTicketsAsync(Guid reservationId) =>
        fixture.WithDbAsync(db => db.Tickets.CountAsync(t => t.ReservationId == reservationId, Ct));

    private static async Task<Guid> ConfirmedMessageIdAsync(TicketFlowDbContext db, Guid reservationId) =>
        (await db.OutboxMessages
            .Where(m => m.RoutingKey == MessageTopology.RoutingKeyFor<ReservationConfirmedV1>())
            .Select(m => new { m.Id, m.Payload })
            .ToListAsync(Ct))
        .Single(m => m.Payload.Contains(reservationId.ToString(), StringComparison.Ordinal))
        .Id;

    private static async Task<int> CountOutboxAsync(TicketFlowDbContext db, string routingKey, Guid reservationId) =>
        (await db.OutboxMessages.Where(m => m.RoutingKey == routingKey).Select(m => m.Payload).ToListAsync(Ct))
        .Count(p => p.Contains(reservationId.ToString(), StringComparison.Ordinal));

    private static async Task<BasicGetResult?> GetAsync(IChannel channel, string queue) =>
        await channel.BasicGetAsync(queue, autoAck: true, Ct);

    /// <summary>Drains the queue until a matching message shows up (other tests' messages are discarded).</summary>
    private static async Task<BasicGetResult?> FindAsync(IChannel channel, string queue, Func<string, bool> predicate)
    {
        while (await GetAsync(channel, queue) is { } message)
        {
            if (predicate(Encoding.UTF8.GetString(message.Body.Span)))
            {
                return message;
            }
        }

        return null;
    }
}

/// <summary>
/// Test consumer on the ticket e-mail queue (no worker consumer of it runs in these tests): fails the first
/// <c>failures</c> calls, then handles messages. No inbox - every delivery reaches the handler.
/// </summary>
internal sealed class FlakyConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<FlakyConsumer> logger,
    int failures) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    private int _calls;

    public int Calls => _calls;

    public System.Collections.Concurrent.ConcurrentBag<Guid> Handled { get; } = [];

    public System.Collections.Concurrent.ConcurrentBag<Type> HandledTypes { get; } = [];

    protected override string QueueName => RabbitMqTopology.TicketEmailQueue;

    protected override bool UseInbox => false;

    protected override Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _calls) <= failures)
        {
            throw new InvalidOperationException("SMTP server is restarting");
        }

        HandledTypes.Add(message.GetType());
        Handled.Add(message.Id);
        return Task.CompletedTask;
    }
}
