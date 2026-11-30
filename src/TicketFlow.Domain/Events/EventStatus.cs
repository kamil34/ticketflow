namespace TicketFlow.Domain.Events;

public enum EventStatus
{
    Scheduled = 0,

    /// <summary>Called off by the organiser: no new reservations, paid ones are refunded.</summary>
    Cancelled = 1,
}
