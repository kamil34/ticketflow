namespace TicketFlow.Domain.Reservations;

public enum ReservationStatus
{
    Pending = 0,
    Confirmed = 1,
    Expired = 2,
    Cancelled = 3,

    /// <summary>Was paid, then the event was cancelled and the money returned.</summary>
    Refunded = 4,
}
