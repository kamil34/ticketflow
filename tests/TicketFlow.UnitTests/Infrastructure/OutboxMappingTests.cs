using System.Text;
using TicketFlow.Contracts;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;

namespace TicketFlow.UnitTests.Infrastructure;

public class OutboxMappingTests
{
    [Fact]
    public void Map_ReservationConfirmed_ProducesVersionedContract()
    {
        var domainEvent = new ReservationConfirmedDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], 120m, DateTimeOffset.UnixEpoch);

        var mapped = Assert.IsType<ReservationConfirmedV1>(IntegrationEventMapper.Map(domainEvent));

        Assert.Equal(domainEvent.ReservationId, mapped.ReservationId);
        Assert.Equal(120m, mapped.TotalPrice);
        Assert.Equal(DateTimeOffset.UnixEpoch, mapped.OccurredAt);
        Assert.Equal("reservation.confirmed.v1", MessageTopology.RoutingKeyFor(mapped.GetType()));
    }

    [Fact]
    public void Map_WaitlistOfferMade_ProducesVersionedContract()
    {
        var domainEvent = new WaitlistOfferMadeDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()],
            DateTimeOffset.UnixEpoch.AddMinutes(5), DateTimeOffset.UnixEpoch);

        var mapped = Assert.IsType<WaitlistOfferMadeV1>(IntegrationEventMapper.Map(domainEvent));

        Assert.Equal(domainEvent.WaitlistEntryId, mapped.WaitlistEntryId);
        Assert.Equal(domainEvent.ReservationId, mapped.ReservationId);
        Assert.Equal(domainEvent.SeatIds, mapped.SeatIds);
        Assert.Equal(domainEvent.ExpiresAt, mapped.ExpiresAt);
        Assert.Equal("waitlist.offer-made.v1", MessageTopology.RoutingKeyFor(mapped.GetType()));
    }

    [Fact]
    public void Topology_WaitlistQueue_ListensToReleasedAndConfirmedReservations()
    {
        var keys = RabbitMqTopology.DurableQueues[RabbitMqTopology.WaitlistOffersQueue];

        Assert.Contains(MessageTopology.RoutingKeyFor<ReservationExpiredV1>(), keys);
        Assert.Contains(MessageTopology.RoutingKeyFor<ReservationCancelledV1>(), keys);
        Assert.Contains(MessageTopology.RoutingKeyFor<ReservationConfirmedV1>(), keys);
        Assert.Equal(
            [MessageTopology.RoutingKeyFor<WaitlistOfferMadeV1>()],
            RabbitMqTopology.DurableQueues[RabbitMqTopology.WaitlistEmailQueue]);
    }

    [Fact]
    public void Serializer_RoundTripsThroughRoutingKey()
    {
        var original = new TicketsIssuedV1(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 3);
        var body = Encoding.UTF8.GetBytes(MessageSerializer.Serialize(original));

        var type = MessageTopology.TypeFor(MessageTopology.RoutingKeyFor<TicketsIssuedV1>())!;
        var restored = MessageSerializer.Deserialize(body, type);

        Assert.Equal(original, restored);
    }

    [Fact]
    public void EveryIntegrationEvent_HasARoutingKey()
    {
        var eventTypes = typeof(IntegrationEvent).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(IntegrationEvent)));

        Assert.All(eventTypes, t => Assert.NotNull(MessageTopology.RoutingKeyFor(t)));
    }
}
