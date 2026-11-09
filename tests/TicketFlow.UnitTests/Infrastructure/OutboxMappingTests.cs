using System.Text;
using TicketFlow.Contracts;
using TicketFlow.Domain.Reservations;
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
