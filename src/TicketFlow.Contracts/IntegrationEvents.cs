namespace TicketFlow.Contracts;

/// <summary>
/// Messages published to RabbitMQ. They are public, versioned contracts between services,
/// deliberately decoupled from internal domain events so the domain can evolve freely.
/// </summary>
public abstract record IntegrationEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset OccurredAt { get; init; }
}

public sealed record ReservationCreatedV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, DateTimeOffset ExpiresAt) : IntegrationEvent;

public sealed record ReservationConfirmedV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, decimal TotalPrice) : IntegrationEvent;

public sealed record ReservationExpiredV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds) : IntegrationEvent;

public sealed record ReservationCancelledV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds) : IntegrationEvent;

public sealed record TicketsIssuedV1(
    Guid ReservationId, Guid EventId, Guid UserId, int TicketCount) : IntegrationEvent;

/// <summary>Released seats are held for a waitlisted user in the pending reservation <paramref name="ReservationId"/>.</summary>
public sealed record WaitlistOfferMadeV1(
    Guid WaitlistEntryId, Guid EventId, Guid UserId, Guid ReservationId, IReadOnlyList<Guid> SeatIds, DateTimeOffset ExpiresAt)
    : IntegrationEvent;
