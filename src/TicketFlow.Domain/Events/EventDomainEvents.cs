using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

public sealed record EventCancelledDomainEvent(Guid EventId, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record EventRescheduledDomainEvent(
    Guid EventId, DateTimeOffset OldStartsAt, DateTimeOffset NewStartsAt, string OldVenue, string NewVenue, DateTimeOffset OccurredAt)
    : IDomainEvent;
