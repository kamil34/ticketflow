namespace TicketFlow.Domain.Waitlist;

public enum WaitlistStatus
{
    /// <summary>In the queue, waiting for released seats.</summary>
    Waiting = 0,

    /// <summary>Seats are held for the user in a pending reservation (<see cref="WaitlistEntry.OfferedReservationId"/>).</summary>
    Offered = 1,

    /// <summary>The user paid for the offered reservation.</summary>
    Fulfilled = 2,

    /// <summary>The offered reservation ran out of time - the seats go to the next person in line.</summary>
    Expired = 3,

    /// <summary>The user left the queue (or declined an offer by cancelling the offered reservation).</summary>
    Left = 4,

    /// <summary>The event was called off while the user was in the queue (or had an offer).</summary>
    EventCancelled = 5,
}
