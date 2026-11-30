using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

public sealed record EventCancelledDomainEvent(Guid EventId, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;
