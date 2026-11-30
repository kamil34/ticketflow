using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Reservations;

public static class ReservationErrors
{
    public static readonly Error NotFound = Error.NotFound("Reservation.NotFound", "Reservation was not found.");
    public static readonly Error NoSeats = Error.Validation("Reservation.NoSeats", "Select at least one seat.");
    public static readonly Error TooManySeats = Error.Validation(
        "Reservation.TooManySeats", $"A single reservation can contain at most {Reservation.MaxSeats} seats.");
    public static readonly Error DuplicateSeats = Error.Validation("Reservation.DuplicateSeats", "The same seat was selected twice.");
    public static readonly Error SeatsFromDifferentEvents = Error.Validation(
        "Reservation.SeatsFromDifferentEvents", "All seats must belong to the same event.");
    public static readonly Error NotPending = Error.Conflict("Reservation.NotPending", "Only pending reservations can be changed.");
    public static readonly Error Expired = Error.Gone("Reservation.Expired", "The seat hold has expired. Please reserve again.");
    public static readonly Error NotYetExpired = Error.Conflict("Reservation.NotYetExpired", "The hold has not expired yet.");
    public static readonly Error NotConfirmed = Error.Conflict("Reservation.NotConfirmed", "Tickets can only be issued for confirmed reservations.");
    public static readonly Error SeatsMismatch = Error.Validation("Reservation.SeatsMismatch", "Provided seats do not match the reservation.");
    public static readonly Error CheckoutMismatch = Error.Conflict(
        "Reservation.CheckoutMismatch", "A different payment checkout is already linked to this reservation.");
    public static readonly Error NotRefunded = Error.Conflict("Reservation.NotRefunded", "The reservation has not been refunded.");
    public static readonly Error ConcurrentUpdate = Error.Conflict("Reservation.ConcurrentUpdate", "The reservation was modified concurrently. Please retry.");
}
