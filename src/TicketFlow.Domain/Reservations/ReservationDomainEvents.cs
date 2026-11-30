using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Reservations;

public sealed record ReservationCreatedDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, DateTimeOffset ExpiresAt, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record ReservationConfirmedDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, decimal TotalPrice, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record ReservationExpiredDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record ReservationCancelledDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record TicketsIssuedDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, int TicketCount, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record ReservationRefundedDomainEvent(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, decimal TotalPrice, DateTimeOffset OccurredAt)
    : IDomainEvent;
