using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

public static class EventErrors
{
    public static readonly Error NotFound = Error.NotFound("Event.NotFound", "Event was not found.");
    public static readonly Error StartsInPast = Error.Validation("Event.StartsInPast", "Event must start in the future.");
    public static readonly Error EmptyLayout = Error.Validation("Event.EmptyLayout", "Event must have at least one seat.");
    public static readonly Error DuplicateRow = Error.Validation("Event.DuplicateRow", "Row labels must be unique.");
    public static readonly Error InvalidRow = Error.Validation("Event.InvalidRow", "Each row needs a label, 1-100 seats and a non-negative price.");
    public static readonly Error TooManySeats = Error.Validation("Event.TooManySeats", $"An event can have at most {Event.MaxSeats} seats.");
    public static readonly Error Cancelled = Error.Conflict("Event.Cancelled", "The event has been cancelled.");
    public static readonly Error NotCancelled = Error.Conflict("Event.NotCancelled", "The event is not cancelled.");
    public static readonly Error ConcurrentUpdate = Error.Conflict("Event.ConcurrentUpdate", "The event was changed by someone else. Reload and try again.");
    public static readonly Error AlreadyCancelled = Error.Conflict("Event.AlreadyCancelled", "The event is already cancelled.");
    public static readonly Error AlreadyStarted = Error.Conflict("Event.AlreadyStarted", "Reservations are closed because the event has already started.");
}
