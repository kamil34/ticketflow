namespace TicketFlow.Domain.Reservations;

/// <summary>Snapshot of a seat at reservation time (price is frozen even if the seat price changes later).</summary>
public sealed record ReservationItem(Guid SeatId, string SeatLabel, decimal Price);
