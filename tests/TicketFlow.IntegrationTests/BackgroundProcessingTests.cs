using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Reservations;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>Tests for the code that runs in the worker: reservation expiry and the outbox relay.</summary>
public class BackgroundProcessingTests(ApiFactory factory)
{
    [Fact]
    public async Task ExpireReservation_AfterHoldElapsed_ReleasesSeatsAndPublishesEvent()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var seatIds = map.Seats.Take(2).Select(s => s.Id).ToList();
        var reservation = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(map.Id, seatIds), Ct)).ReadAsync<ReservationDto>();

        // Move the hold into the past instead of waiting 10 minutes.
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "ExpiresAt" = now() - interval '1 minute' WHERE "Id" = {reservation.Id}""", Ct));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var ids = (await scope.ServiceProvider
                .GetRequiredService<IQueryHandler<GetExpiredReservationIdsQuery, IReadOnlyList<Guid>>>()
                .Handle(new GetExpiredReservationIdsQuery(1000), Ct)).Value;
            Assert.Contains(reservation.Id, ids);

            var expired = await scope.ServiceProvider
                .GetRequiredService<ICommandHandler<ExpireReservationCommand, bool>>()
                .Handle(new ExpireReservationCommand(reservation.Id), Ct);
            Assert.True(expired.Value);
        }

        var (status, freeSeats, expiredEvents) = await factory.WithDbAsync(async db => (
            (await db.Reservations.SingleAsync(r => r.Id == reservation.Id, Ct)).Status,
            await db.Seats.CountAsync(s => seatIds.Contains(s.Id) && s.Status == SeatStatus.Available, Ct),
            (await db.OutboxMessages.Where(m => m.RoutingKey == "reservation.expired.v1").Select(m => m.Payload).ToListAsync(Ct))
                .Count(p => p.Contains(reservation.Id.ToString(), StringComparison.Ordinal))));

        Assert.Equal(ReservationStatus.Expired, status);
        Assert.Equal(2, freeSeats);
        Assert.Equal(1, expiredEvents);
    }

    [Fact]
    public async Task OutboxProcessor_TwoReplicasInParallel_PublishEachMessageExactlyOnce()
    {
        var ours = Enumerable.Range(0, 60).Select(_ => Guid.CreateVersion7()).ToList();
        await factory.WithDbAsync(async db =>
        {
            db.OutboxMessages.AddRange(ours.Select(id => new OutboxMessage
            {
                Id = id,
                RoutingKey = "test.message",
                Payload = "{}",
                OccurredAt = DateTimeOffset.UtcNow,
            }));
            return await db.SaveChangesAsync(Ct);
        });

        var publisher = new RecordingPublisher();
        var options = new OutboxOptions { BatchSize = 10 };

        async Task RunReplicaAsync()
        {
            while (true)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var processor = new OutboxProcessor(
                    scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>(), publisher, TimeProvider.System,
                    NullLogger<OutboxProcessor>.Instance);
                if (await processor.ProcessBatchAsync(options, Ct) == 0)
                {
                    return;
                }
            }
        }

        await Task.WhenAll(RunReplicaAsync(), RunReplicaAsync());

        var published = publisher.Published.ToList();
        Assert.Equal(published.Count, published.Distinct().Count()); // FOR UPDATE SKIP LOCKED: no row published twice
        Assert.All(ours, id => Assert.Contains(id, published));
    }

    [Fact]
    public async Task OutboxProcessor_BrokerDown_DoesNotUseUpTheMessagesRetryAttempts()
    {
        var id = Guid.CreateVersion7();
        await factory.WithDbAsync(async db =>
        {
            // Oldest row in the table, so the relay picks it first.
            db.OutboxMessages.Add(new OutboxMessage { Id = id, RoutingKey = "test.broker-down", Payload = "{}", OccurredAt = DateTimeOffset.UnixEpoch });
            return await db.SaveChangesAsync(Ct);
        });

        var options = new OutboxOptions { BatchSize = 1, MaxAttempts = 3 };
        for (var i = 0; i < options.MaxAttempts + 2; i++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var processor = new OutboxProcessor(
                scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>(), new BrokerDownPublisher(), TimeProvider.System,
                NullLogger<OutboxProcessor>.Instance);
            Assert.Equal(0, await processor.ProcessBatchAsync(options, Ct));
        }

        var row = await factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id, Ct));
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.ProcessedAt);

        await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.Id == id).ExecuteDeleteAsync(Ct));
    }

    private sealed class BrokerDownPublisher : IMessagePublisher
    {
        public Task PublishAsync(
            string routingKey, Guid messageId, ReadOnlyMemory<byte> body, IDictionary<string, object?>? headers, CancellationToken cancellationToken) =>
            throw new AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Library, 320, "connection lost"));
    }

    private sealed class RecordingPublisher : IMessagePublisher
    {
        public ConcurrentBag<Guid> Published { get; } = [];

        public async Task PublishAsync(
            string routingKey, Guid messageId, ReadOnlyMemory<byte> body, IDictionary<string, object?>? headers, CancellationToken cancellationToken)
        {
            await Task.Delay(2, cancellationToken); // widen the window in which both replicas compete
            Published.Add(messageId);
        }
    }
}
