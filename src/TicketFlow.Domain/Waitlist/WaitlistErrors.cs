using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Waitlist;

public static class WaitlistErrors
{
    public static readonly Error InvalidSeatCount = Error.Validation(
        "Waitlist.InvalidSeatCount", $"You can wait for 1-{WaitlistEntry.MaxRequestedSeats} seats.");
    public static readonly Error SeatsAvailable = Error.Conflict(
        "Waitlist.SeatsAvailable", "Seats are still available for this event - reserve them directly.");
    public static readonly Error AlreadyJoined = Error.Conflict(
        "Waitlist.AlreadyJoined", "You are already on the waitlist for this event.");
    public static readonly Error NotFound = Error.NotFound("Waitlist.NotFound", "You are not on the waitlist for this event.");
    public static readonly Error NotWaiting = Error.Conflict("Waitlist.NotWaiting", "The waitlist entry is no longer waiting.");
    public static readonly Error OfferPending = Error.Conflict(
        "Waitlist.OfferPending", "Seats are already held for you - confirm or cancel that reservation instead.");
    public static readonly Error OfferMismatch = Error.Validation(
        "Waitlist.OfferMismatch", "The offer does not match the waitlist entry.");
    public static readonly Error ConcurrentUpdate = Error.Conflict(
        "Waitlist.ConcurrentUpdate", "Your waitlist entry has just changed. Please refresh.");
}
