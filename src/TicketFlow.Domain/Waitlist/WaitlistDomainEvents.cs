using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Waitlist;

public sealed record WaitlistOfferMadeDomainEvent(
    Guid WaitlistEntryId,
    Guid EventId,
    Guid UserId,
    Guid ReservationId,
    IReadOnlyList<Guid> SeatIds,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt) : IDomainEvent;
