using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Tickets;

public static class TicketErrors
{
    public static readonly Error NotFound = Error.NotFound("Ticket.NotFound", "Ticket was not found.");

    // Deliberately vague: the gate must not learn *why* a token is rejected (malformed vs. forged).
    public static readonly Error InvalidToken = Error.Validation("Ticket.InvalidToken", "The ticket code is not valid.");

    public static readonly Error Transferred = Error.Conflict(
        "Ticket.Transferred", "This ticket was passed on to someone else - its QR code is no longer valid.");

    public static readonly Error TransferToSelf = Error.Validation("Ticket.TransferToSelf", "You already hold this ticket.");

    public static readonly Error RecipientNotFound = Error.NotFound(
        "Ticket.RecipientNotFound", "There is no TicketFlow account with this e-mail, or its owner hasn't confirmed it yet. Ask the person to sign up and confirm the address.");

    public static readonly Error WrongEvent = Error.Conflict("Ticket.WrongEvent", "This ticket is for a different event.");

    public static readonly Error CheckInClosed = Error.Conflict("Ticket.CheckInClosed", "Check-in for this event is already closed.");

    public static Error CheckInNotOpenYet(DateTimeOffset opensAt) =>
        Error.Conflict("Ticket.CheckInNotOpen", $"Check-in opens at {opensAt:yyyy-MM-dd HH:mm} UTC.") with
        {
            Metadata = new Dictionary<string, object?> { ["opensAt"] = opensAt },
        };

    public static Error AlreadyCheckedIn(DateTimeOffset checkedInAt) =>
        Error.Conflict("Ticket.AlreadyCheckedIn", $"Ticket was already used at {checkedInAt:yyyy-MM-dd HH:mm:ss} UTC.") with
        {
            Metadata = new Dictionary<string, object?> { ["checkedInAt"] = checkedInAt },
        };
}
